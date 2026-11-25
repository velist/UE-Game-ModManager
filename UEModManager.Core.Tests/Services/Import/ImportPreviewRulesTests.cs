using UEModManager.Models;
using UEModManager.Services.Import;

namespace UEModManager.Core.Tests.Services.Import;

/// <summary>导入预览的去向说明与前置条件判定。</summary>
public class ImportPreviewRulesTests
{
    private static string P(params string[] parts) => Path.Combine(parts);

    [Fact]
    public void 生化危机_按REFramework的加载方式说明去向()
    {
        Assert.Contains("pak_mods", ImportPreviewRules.DescribeDestination(EngineType.REEngine, PackageKind.Mod, "x.pak", null));
        Assert.Contains("natives", ImportPreviewRules.DescribeDestination(EngineType.REEngine, PackageKind.Plugin, P("natives", "stm", "a.tex.1"), null));
        Assert.Contains("autorun", ImportPreviewRules.DescribeDestination(EngineType.REEngine, PackageKind.Plugin, P("reframework", "autorun", "a.lua"), null));
        Assert.Equal("游戏根目录", ImportPreviewRules.DescribeDestination(EngineType.REEngine, PackageKind.Plugin, "dinput8.dll", null));
    }

    [Fact]
    public void GTA5_档案补丁说明写进哪个rpf_原版不动()
    {
        // 导入服务记的目标路径是档案本身，只有文件名带 .gta5patch
        var label = ImportPreviewRules.DescribeDestination(EngineType.RageEngine, PackageKind.Plugin,
            P("mods", "update", "update.rpf"), null, "update.rpf.gta5patch");
        Assert.Contains(@"mods\update\update.rpf", label);
        Assert.Contains("原版不动", label);
        Assert.Contains("scripts", ImportPreviewRules.DescribeDestination(EngineType.RageEngine, PackageKind.Plugin, P("scripts", "a.dll"), null));
    }

    [Fact]
    public void UE插件_带安装根时显示安装根()
        => Assert.Equal(@"游戏目录\Binaries\Win64",
            ImportPreviewRules.DescribeDestination(EngineType.UnrealEngine, PackageKind.Plugin, "dwmapi.dll", "Binaries/Win64"));

    [Fact]
    public void 去向按首次出现顺序分组计数()
    {
        var groups = ImportPreviewRules.GroupDestinations(EngineType.REEngine, PackageKind.Plugin,
            [(P("natives", "a"), null), (P("reframework", "autorun", "x.lua"), null), (P("natives", "b"), null)], null);
        Assert.Equal(2, groups.Count);
        Assert.Equal(2, groups[0].FileCount);
        Assert.Contains("natives", groups[0].Label);
    }

    private static ImportEnvironment Env(EngineType engine, bool enhanced = false, bool hasRef = false,
        bool looseDisabled = false, params string[] files)
        => new(engine, enhanced, hasRef, looseDisabled, name => files.Contains(name, StringComparer.OrdinalIgnoreCase));

    [Fact]
    public void 生化危机_没装REFramework时可一键安装_自带dinput8的不提示()
    {
        var targets = new List<(PackageKind, string)> { (PackageKind.Mod, "x.pak") };
        var missing = Assert.Single(ImportPreviewRules.CheckPrerequisites(Env(EngineType.REEngine), targets));
        Assert.Equal(ImportPreviewRules.PrerequisiteREFramework, missing.Id);
        Assert.True(missing.CanAutoFix);

        Assert.Empty(ImportPreviewRules.CheckPrerequisites(Env(EngineType.REEngine),
            [(PackageKind.Plugin, "dinput8.dll"), (PackageKind.Plugin, "reframework_revision.txt")]));
    }

    private static ImportEnvironment UeEnv(bool ue4ssMissing)
        => Env(EngineType.UnrealEngine) with
        {
            Ue4ssMissing = ue4ssMissing,
            ScriptModRules = UEModManager.Core.Tests.Services.Loaders.Ue4ssLoaderTests.UnrealRules,
        };

    [Fact]
    public void UE_导入脚本MOD而没装UE4SS_提示一键安装_并说明版本以MOD说明为准()
    {
        var missing = Assert.Single(ImportPreviewRules.CheckPrerequisites(UeEnv(ue4ssMissing: true),
            [(PackageKind.Plugin, P("ue4ss", "Mods", "CoolMod", "Scripts", "main.lua"))]));

        Assert.Equal(ImportPreviewRules.PrerequisiteUe4ss, missing.Id);
        Assert.True(missing.CanAutoFix);
        Assert.Contains("以 MOD 说明为准", missing.Detail);

        // 老式结构的 MOD 目录同样认
        Assert.Single(ImportPreviewRules.CheckPrerequisites(UeEnv(ue4ssMissing: true),
            [(PackageKind.Plugin, P("Mods", "CoolMod", "dlls", "main.dll"))]));
    }

    [Fact]
    public void UE_只有pak或配置_或者已经装了UE4SS_不打扰()
    {
        Assert.Empty(ImportPreviewRules.CheckPrerequisites(UeEnv(ue4ssMissing: true),
            [(PackageKind.Mod, "x.pak"), (PackageKind.Config, "Engine.ini"), (PackageKind.Plugin, "version.dll")]));
        Assert.Empty(ImportPreviewRules.CheckPrerequisites(UeEnv(ue4ssMissing: false),
            [(PackageKind.Plugin, P("ue4ss", "Mods", "CoolMod", "Scripts", "main.lua"))]));
    }

    [Fact]
    public void UE_这批文件自己带着UE4SS本体_不提示()
    {
        Assert.Empty(ImportPreviewRules.CheckPrerequisites(UeEnv(ue4ssMissing: true),
        [
            (PackageKind.Plugin, "dwmapi.dll"), (PackageKind.Plugin, P("ue4ss", "UE4SS.dll")),
            (PackageKind.Plugin, P("ue4ss", "Mods", "BPModLoaderMod", "Scripts", "main.lua")),
        ]));
    }

    [Fact]
    public void 生化危机_natives且LooseFileLoader关着时提示开启()
    {
        var result = ImportPreviewRules.CheckPrerequisites(Env(EngineType.REEngine, hasRef: true, looseDisabled: true),
            [(PackageKind.Plugin, P("natives", "stm", "a.tex.1"))]);
        Assert.Equal(ImportPreviewRules.PrerequisiteLooseFileLoader, Assert.Single(result).Id);

        // 只有 pak 时不需要 LooseFileLoader
        Assert.Empty(ImportPreviewRules.CheckPrerequisites(Env(EngineType.REEngine, hasRef: true, looseDisabled: true),
            [(PackageKind.Mod, "x.pak")]));
    }

    [Fact]
    public void GTA5_mods文件夹按版本要求OpenIV或OpenRPF()
    {
        var targets = new List<(PackageKind, string)> { (PackageKind.Plugin, P("mods", "update", "update.rpf") + ".gta5patch") };

        var legacy = ImportPreviewRules.CheckPrerequisites(Env(EngineType.RageEngine, files: "dinput8.dll"), targets);
        Assert.Contains("OpenIV.asi", Assert.Single(legacy).Title);

        var enhanced = ImportPreviewRules.CheckPrerequisites(Env(EngineType.RageEngine, enhanced: true, files: "dinput8.dll"), targets);
        Assert.Contains("OpenRPF.asi", Assert.Single(enhanced).Title);

        Assert.Empty(ImportPreviewRules.CheckPrerequisites(Env(EngineType.RageEngine, files: ["dinput8.dll", "OpenIV.asi"]), targets));
    }

    [Fact]
    public void GTA5_脚本需要ScriptHookV与SHVDN_都不能代为下载()
    {
        var result = ImportPreviewRules.CheckPrerequisites(Env(EngineType.RageEngine), [(PackageKind.Plugin, P("scripts", "Trainer.dll"))]);
        Assert.Contains(result, p => p.Id == ImportPreviewRules.PrerequisiteScriptHookV);
        Assert.Contains(result, p => p.Id == ImportPreviewRules.PrerequisiteScriptHookVDotNet);
        Assert.All(result, p => Assert.False(p.CanAutoFix));

        // 同一批里自带了运行时就算满足
        Assert.Empty(ImportPreviewRules.CheckPrerequisites(Env(EngineType.RageEngine),
        [
            (PackageKind.Plugin, P("scripts", "Trainer.dll")), (PackageKind.Plugin, "ScriptHookV.dll"),
            (PackageKind.Plugin, "dinput8.dll"), (PackageKind.Plugin, "ScriptHookVDotNet.asi"),
        ]));
    }

    [Fact]
    public void UE游戏没有额外前置()
        => Assert.Empty(ImportPreviewRules.CheckPrerequisites(Env(EngineType.UnrealEngine), [(PackageKind.Mod, "a_P.pak")]));
}
