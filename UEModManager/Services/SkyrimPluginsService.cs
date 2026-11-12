using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;
using UEModManager.Models;
using UEModManager.Services.Plugins;

namespace UEModManager.Services
{
    /// <summary>
    /// 上古卷轴5 特别版的 plugins.txt：从最终视图里找出启用的插件，读文件头、排顺序、查前置，生成文件内容。
    ///
    /// 虚拟加载时内容写进方案自己的副本，再由启动器映射到游戏读取的位置，玩家原来的 plugins.txt 不动；
    /// 复制部署时直接写入原位置，第一次写之前备份原文件。
    /// </summary>
    public class SkyrimPluginsService
    {
        private const string BackupSuffix = ".UEModManager-backup";
        private readonly ILogger<SkyrimPluginsService> _logger;
        private readonly string _gameLocalDirectory;

        public SkyrimPluginsService(ILogger<SkyrimPluginsService> logger)
            : this(logger, Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Skyrim Special Edition"))
        {
        }

        /// <summary>测试用构造函数。DI 走上面的单参数版本。</summary>
        public SkyrimPluginsService(ILogger<SkyrimPluginsService> logger, string gameLocalDirectory)
        {
            _logger = logger;
            _gameLocalDirectory = gameLocalDirectory;
        }

        /// <summary>游戏读取的 plugins.txt（Steam 版）。</summary>
        public string GamePluginsTxtPath => Path.Combine(_gameLocalDirectory, "plugins.txt");

        public SkyrimLoadOrderResult Resolve(ResolvedView view)
        {
            var dataDirectory = Path.GetFullPath(Path.Combine(view.GameRootPath, "Data"));
            var candidates = view.Entries
                .Where(e => SkyrimLoadOrder.IsPluginFile(e.TargetAbsolutePath)
                            && string.Equals(Path.GetDirectoryName(Path.GetFullPath(e.TargetAbsolutePath)),
                                dataDirectory, StringComparison.OrdinalIgnoreCase))
                .OrderBy(e => e.Priority)
                .ThenBy(e => Path.GetFileName(e.TargetAbsolutePath), StringComparer.OrdinalIgnoreCase)
                .Select(e => new PluginCandidate(Path.GetFileName(e.TargetAbsolutePath), ReadHeader(e.SourceAbsolutePath)))
                .ToList();

            var inGameFolder = Directory.Exists(dataDirectory)
                ? Directory.EnumerateFiles(dataDirectory).Where(SkyrimLoadOrder.IsPluginFile).Select(Path.GetFileName).OfType<string>().ToList()
                : [];

            var result = SkyrimLoadOrder.Resolve(candidates, inGameFolder);
            foreach (var problem in result.Problems)
                _logger.LogWarning("Skyrim plugin problem: {Kind} {Plugin} {Detail}", problem.Kind, problem.Plugin, problem.Detail);
            _logger.LogInformation("Skyrim load order: {Count} plugins", result.Order.Count);
            return result;
        }

        /// <summary>
        /// 插件顺序页的内容：本体与创意俱乐部、启用的 MOD 插件（带所属 MOD）、缺前置时库里能补上的 MOD。
        /// 与 <see cref="Resolve"/> 用同一份最终视图，页面上看到的就是启动时会写进 plugins.txt 的顺序。
        /// </summary>
        public SkyrimPluginReportResult BuildReport(ResolvedView view, IReadOnlyList<LibraryPlugin> libraryPlugins)
        {
            var dataDirectory = Path.GetFullPath(Path.Combine(view.GameRootPath, "Data"));
            var owned = view.Entries
                .Where(e => IsInDataDirectory(e.TargetAbsolutePath, dataDirectory))
                .OrderBy(e => e.Priority)
                .ThenBy(e => Path.GetFileName(e.TargetAbsolutePath), StringComparer.OrdinalIgnoreCase)
                .Select(e => new OwnedPlugin(Path.GetFileName(e.TargetAbsolutePath), ReadHeader(e.SourceAbsolutePath),
                    e.PackageKey, e.PackageDisplayName))
                .ToList();

            var inGameFolder = Directory.Exists(dataDirectory)
                ? Directory.EnumerateFiles(dataDirectory).Where(SkyrimLoadOrder.IsPluginFile).Select(Path.GetFileName).OfType<string>().ToList()
                : [];
            var inGameSet = new HashSet<string>(inGameFolder, StringComparer.OrdinalIgnoreCase);

            // 本体总是先加载；创意俱乐部按 Skyrim.ccc 的顺序，只有文件在才加载。
            var implicitPlugins = SkyrimLoadOrder.ImplicitMasters
                .Where(m => inGameSet.Count == 0 || inGameSet.Contains(m))
                .ToList();
            var cccPath = Path.Combine(view.GameRootPath, "Skyrim.ccc");
            try
            {
                if (File.Exists(cccPath))
                    implicitPlugins.AddRange(SkyrimPluginReport.ParseCreationClubList(File.ReadAllText(cccPath))
                        .Where(inGameSet.Contains));
            }
            catch (IOException ex)
            {
                _logger.LogWarning(ex, "Cannot read Skyrim.ccc");
            }

            return SkyrimPluginReport.Build(implicitPlugins, owned, inGameFolder, libraryPlugins);
        }

        /// <summary>读一个库里插件的前置（给"一键修好"逐层补前置用）。读不出时返回空列表。</summary>
        public IReadOnlyList<string> ReadMasters(string sourcePath) => ReadHeader(sourcePath)?.Masters ?? [];

        public static bool IsInDataDirectory(string targetAbsolutePath, string dataDirectory)
            => SkyrimLoadOrder.IsPluginFile(targetAbsolutePath)
               && string.Equals(Path.GetDirectoryName(Path.GetFullPath(targetAbsolutePath)), dataDirectory,
                   StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// SKSE 与游戏版本是否匹配。<paramref name="deployedRootFiles"/> 是这次会部署进游戏根目录的文件（SKSE 装成 MOD 时），
        /// 与游戏根目录里已有的文件合起来判断。
        /// </summary>
        public SkseStatus EvaluateSkse(string gameRootPath, IEnumerable<string> deployedRootFiles)
        {
            if (string.IsNullOrWhiteSpace(gameRootPath))
                return new SkseStatus(SkseState.Unknown, null, []);
            var names = new List<string>(deployedRootFiles.Select(Path.GetFileName).OfType<string>());
            string? version = null;
            try
            {
                if (Directory.Exists(gameRootPath))
                    names.AddRange(Directory.EnumerateFiles(gameRootPath).Select(Path.GetFileName).OfType<string>());
                var exe = Path.Combine(gameRootPath, "SkyrimSE.exe");
                if (File.Exists(exe))
                    version = System.Diagnostics.FileVersionInfo.GetVersionInfo(exe).FileVersion;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Cannot read SKSE / game version");
            }
            return SkseCompatibility.Evaluate(version, names);
        }

        /// <summary>阻止启动的问题，翻译成玩家能看懂的话；没有则返回 null。</summary>
        public static string? DescribeBlockingProblems(SkyrimLoadOrderResult result)
        {
            var lines = result.Problems.Select(p => p.Kind switch
            {
                PluginProblemKind.MissingMaster => $"“{p.Plugin}”需要前置“{p.Detail}”，但它没有安装或没有启用。",
                PluginProblemKind.TooManyFullPlugins => $"完整插件数量超过游戏上限（{p.Detail}），请关掉一些 MOD。",
                PluginProblemKind.TooManyLightPlugins => $"轻量插件数量超过游戏上限（{p.Detail}），请关掉一些 MOD。",
                _ => null,
            }).OfType<string>().ToList();
            if (lines.Count == 0) return null;
            var shown = lines.Take(3).ToList();
            if (lines.Count > shown.Count) shown.Add($"……还有 {lines.Count - shown.Count} 个问题。");
            return string.Join(Environment.NewLine, shown);
        }

        /// <summary>写方案自己的 plugins.txt 副本（虚拟加载用）。</summary>
        public void WriteProfileCopy(string path, IEnumerable<string> order)
            => WriteAtomically(path, Encode(SkyrimLoadOrder.BuildPluginsTxt(order)));

        /// <summary>直接写游戏读取的 plugins.txt（复制部署用）。第一次写之前备份玩家原来的文件。</summary>
        public void WriteGameFile(IEnumerable<string> order)
        {
            var path = GamePluginsTxtPath;
            var backup = path + BackupSuffix;
            if (File.Exists(path) && !File.Exists(backup))
            {
                File.Copy(path, backup);
                _logger.LogInformation("Backed up original plugins.txt to {Backup}", backup);
            }
            WriteAtomically(path, Encode(SkyrimLoadOrder.BuildPluginsTxt(order)));
        }

        private BethesdaPluginHeader? ReadHeader(string path)
        {
            try
            {
                using var stream = File.OpenRead(path);
                return BethesdaPluginHeaderReader.Read(stream);
            }
            catch (IOException ex)
            {
                _logger.LogWarning(ex, "Cannot read plugin header: {Path}", path);
                return null;
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogWarning(ex, "Cannot read plugin header: {Path}", path);
                return null;
            }
        }

        /// <summary>
        /// 游戏按系统 ANSI 代码页读 plugins.txt。插件名几乎都是英文，ANSI 与 UTF-8 结果相同；
        /// 中文名插件只有按系统代码页（简体中文系统为 GBK）写，游戏才能打开对应文件。
        /// </summary>
        private static byte[] Encode(string content)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding((int)GetACP()).GetBytes(content);
        }

        private static void WriteAtomically(string path, byte[] bytes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, overwrite: true);
        }

        [DllImport("kernel32.dll")]
        private static extern uint GetACP();
    }
}
