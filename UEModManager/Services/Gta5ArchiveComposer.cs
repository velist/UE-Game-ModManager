using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using UEModManager.Services.Gta5;
using UEModManager.Services.Gta5.Rpf;

namespace UEModManager.Services
{
    /// <summary>
    /// 从玩家本机游戏 exe 里提取 GTA5 加密材料（只在内存里，进程结束即消失）。
    /// 绝不写盘、不打包、不进日志 —— 见 docs/plans/gta5-phase2-open-source-survey.md §2。
    /// </summary>
    public sealed class Gta5KeyProvider
    {
        private readonly ILogger<Gta5KeyProvider> _logger;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private string? _cachedFor;
        private Gta5CryptoKeys? _cached;

        public Gta5KeyProvider(ILogger<Gta5KeyProvider> logger) => _logger = logger;

        /// <summary>提取（同一个 exe 只提取一次）。找不到时抛带中文说明的 <see cref="Rpf7KeysRequiredException"/>。</summary>
        public async Task<Gta5CryptoKeys> GetKeysAsync(string gameRoot)
        {
            var exe = Gta5Game.MainExecutables(Gta5Edition.Legacy)
                .Concat(Gta5Game.MainExecutables(Gta5Edition.Enhanced))
                .Select(name => Path.Combine(gameRoot, name))
                .FirstOrDefault(File.Exists)
                ?? throw new Rpf7KeysRequiredException("游戏目录里找不到 GTA5.exe / GTA5_Enhanced.exe，无法读取加密的原版 update.rpf。");

            var info = new FileInfo(exe);
            var identity = $"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";

            await _gate.WaitAsync();
            try
            {
                if (_cached != null && _cachedFor == identity) return _cached;

                _logger.LogInformation("从游戏程序里提取 RPF 解密材料: {Exe}", Path.GetFileName(exe));
                var bytes = await File.ReadAllBytesAsync(exe);
                var result = await Task.Run(() => Gta5KeyExtractor.Extract(bytes));
                if (result.Keys == null)
                {
                    _logger.LogWarning("没能从 {Exe} 提取解密材料，缺：{Missing}", Path.GetFileName(exe), string.Join("、", result.Missing));
                    throw new Rpf7KeysRequiredException(
                        $"没能从 {Path.GetFileName(exe)} 里找到读取原版 update.rpf 所需的解密数据（缺：{string.Join("、", result.Missing)}）。" +
                        "管理器不会附带任何密钥。可以先用 OpenIV 或 OIV Package Installer 在 mods 文件夹里生成一次 update.rpf 副本，" +
                        "管理器会以那份副本为基础继续安装。");
                }

                _cached = result.Keys;
                _cachedFor = identity;
                return result.Keys;
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    /// <summary>
    /// GTA5 档案合成：基底档案 + 当前启用 MOD 的补丁（按加载顺序）→ 生成 <c>mods\</c> 里的那一份 OPEN 档案。
    /// 原版档案只读打开，一个字节都不改。生成物按输入内容寻址存放，相同输入不重复生成。
    ///
    /// 基底按顺序取：① 某个 MOD 自带的整份副本（调用方传入）；② 目标位置已有、但不是管理器生成的副本
    /// （玩家用 OpenIV 做的）→ 第一次遇到时快照下来，此后以快照为基底；③ 原版档案。
    /// </summary>
    public sealed class Gta5ArchiveComposer
    {
        private const int QuickFingerprintWindow = 1 << 20;

        private readonly ILogger<Gta5ArchiveComposer> _logger;
        private readonly Func<string> _root;
        private readonly Gta5KeyProvider _keys;

        public Gta5ArchiveComposer(ILogger<Gta5ArchiveComposer> logger, OverwriteStore overwriteStore, Gta5KeyProvider keys)
            : this(logger, () => Path.Combine(overwriteStore.OverwriteRoot, "Gta5Composed"), keys)
        {
        }

        /// <summary>测试用：指定生成物根目录。</summary>
        public Gta5ArchiveComposer(ILogger<Gta5ArchiveComposer> logger, Func<string> root, Gta5KeyProvider keys)
        {
            _logger = logger;
            _root = root;
            _keys = keys;
        }

        /// <summary>一个参与合成的补丁。</summary>
        public sealed record PatchInput(string Source, string BundlePath, string BundleHash);

        /// <summary>
        /// 合成，返回生成物的完整路径。
        /// </summary>
        /// <param name="gameRoot">游戏根。</param>
        /// <param name="modsTarget">相对游戏根的目标，如 <c>mods\update\update.rpf</c>。</param>
        /// <param name="plainBase">某个 MOD 自带的整份副本（及其哈希），没有为 null。</param>
        /// <param name="patches">补丁，按应用顺序（最后一个优先级最高）。</param>
        public async Task<string> ComposeAsync(
            string gameRoot, string modsTarget, (string Path, string Hash)? plainBase, IReadOnlyList<PatchInput> patches,
            ICollection<string>? warnings = null)
        {
            var target = Gta5ArchivePaths.Normalize(modsTarget);
            var directory = Path.Combine(_root(), Scope(gameRoot, target));
            Directory.CreateDirectory(directory);
            var state = LoadState(directory);

            var (basePath, baseIdentity) = ResolveBase(gameRoot, target, plainBase, directory, state);
            var key = Hash(string.Join("\n", new[] { "v1", target, baseIdentity }.Concat(patches.Select(p => p.BundleHash))));
            var output = Path.Combine(directory, key + Path.GetExtension(target));
            if (File.Exists(output)) return output;

            var collected = warnings ?? new List<string>();
            byte[] bytes;
            try
            {
                bytes = Compose(basePath, Path.GetFileName(target), patches, null, collected);
            }
            catch (Rpf7KeysRequiredException)
            {
                var keys = await _keys.GetKeysAsync(gameRoot);
                collected.Clear();
                bytes = Compose(basePath, Path.GetFileName(target), patches, keys, collected);
            }

            foreach (var warning in collected)
                _logger.LogWarning("合成 {Target}: {Warning}", target, warning);

            var temp = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllBytesAsync(temp, bytes);
                File.Move(temp, output, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }

            state.Generated.Add(QuickFingerprint(output));
            SaveState(directory, state);
            _logger.LogInformation("已合成 {Target}: {Count} 个补丁，基底 {Base}", target, patches.Count, basePath ?? "（新建）");
            return output;
        }

        private static byte[] Compose(string? basePath, string archiveName, IReadOnlyList<PatchInput> patches,
            Gta5CryptoKeys? keys, ICollection<string> warnings)
        {
            var archive = basePath == null
                ? Rpf7Archive.CreateEmpty(archiveName, keys)
                : Rpf7Archive.Read(File.ReadAllBytes(basePath), archiveName, keys);

            foreach (var patch in patches)
            {
                var (recipe, payload) = Gta5PatchBundle.Read(File.ReadAllBytes(patch.BundlePath));
                Gta5ArchivePatcher.Apply(archive, recipe.Operations, payload, patch.Source, warnings);
            }

            return archive.Write();
        }

        private (string? Path, string Identity) ResolveBase(
            string gameRoot, string target, (string Path, string Hash)? plainBase, string directory, ComposerState state)
        {
            if (plainBase is { } plain) return (plain.Path, "plain:" + plain.Hash);

            var deployed = Path.Combine(gameRoot, target);
            if (File.Exists(deployed))
            {
                var fingerprint = QuickFingerprint(deployed);
                if (!state.Generated.Contains(fingerprint))
                {
                    // 玩家自己的副本（例如 OpenIV 生成的）：快照下来作为基底，部署层会备份 / 还原它本身
                    var snapshot = Path.Combine(directory, "base-" + fingerprint + Path.GetExtension(target));
                    if (!File.Exists(snapshot))
                    {
                        File.Copy(deployed, snapshot + ".tmp", overwrite: true);
                        File.Move(snapshot + ".tmp", snapshot, overwrite: true);
                        _logger.LogInformation("把已有的 {Target} 快照为合成基底", target);
                    }
                    state.BaseSnapshot = Path.GetFileName(snapshot);
                    SaveState(directory, state);
                }
            }
            else if (state.BaseSnapshot != null)
            {
                // 玩家的副本已经不在了（自己删掉了）：回到原版
                state.BaseSnapshot = null;
                SaveState(directory, state);
            }

            if (state.BaseSnapshot != null)
            {
                var snapshot = Path.Combine(directory, state.BaseSnapshot);
                if (File.Exists(snapshot)) return (snapshot, "snapshot:" + state.BaseSnapshot);
            }

            var vanilla = Path.Combine(gameRoot, Gta5ArchivePaths.FromModsPath(target));
            if (File.Exists(vanilla))
            {
                var info = new FileInfo(vanilla);
                return (vanilla, $"vanilla:{info.Length}:{info.LastWriteTimeUtc.Ticks}");
            }

            return (null, "empty");
        }

        /// <summary>大小 + 首尾各 1 MB 的 SHA256：区分"是不是管理器生成的那份"，不用每次读完几百 MB。</summary>
        private static string QuickFingerprint(string path)
        {
            using var stream = File.OpenRead(path);
            using var sha = SHA256.Create();
            var buffer = new byte[QuickFingerprintWindow];
            var read = stream.Read(buffer, 0, buffer.Length);
            sha.TransformBlock(buffer, 0, read, null, 0);
            if (stream.Length > QuickFingerprintWindow * 2L)
            {
                stream.Seek(-QuickFingerprintWindow, SeekOrigin.End);
                read = stream.Read(buffer, 0, buffer.Length);
                sha.TransformBlock(buffer, 0, read, null, 0);
            }
            var lengthBytes = BitConverter.GetBytes(stream.Length);
            sha.TransformFinalBlock(lengthBytes, 0, lengthBytes.Length);
            return Convert.ToHexString(sha.Hash!)[..32];
        }

        private static string Scope(string gameRoot, string target)
            => Hash(Path.GetFullPath(gameRoot).TrimEnd('\\', '/').ToLowerInvariant() + "\n" + target.ToLowerInvariant())[..24];

        private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

        private sealed class ComposerState
        {
            public HashSet<string> Generated { get; set; } = new(StringComparer.OrdinalIgnoreCase);
            public string? BaseSnapshot { get; set; }
        }

        private static ComposerState LoadState(string directory)
        {
            var path = Path.Combine(directory, "state.json");
            try
            {
                return File.Exists(path)
                    ? JsonSerializer.Deserialize<ComposerState>(File.ReadAllText(path)) ?? new ComposerState()
                    : new ComposerState();
            }
            catch (JsonException)
            {
                return new ComposerState();
            }
        }

        private static void SaveState(string directory, ComposerState state)
        {
            var path = Path.Combine(directory, "state.json");
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(state));
            File.Move(path + ".tmp", path, overwrite: true);
        }
    }
}
