using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UEModManager.Models;
using UEModManager.Tests.Views;

namespace UEModManager.Tests.Models;

/// <summary>
/// "安装位置由导入规则决定、玩家不必填安装目录"这件事归引擎档案管。
///
/// 事故原型：两条游戏分支合并时，导入确认框的判据是两边拼出来的 ——
/// <c>RootLayout 非空 || 引擎是 RE 或 RAGE</c>，后半句直接在界面里列举引擎；导入服务里另有一份
/// <c>IsReEngine || IsGta5</c>。确认框负责"不问"，服务负责"不采用"，名单却各写各的：
/// 加一个引擎漏改一处，玩家要么被要一个根本不会用的目录，要么填了目录被悄悄丢掉。
/// 现在两处都只读 <see cref="EngineProfile.LayoutDecidesInstallPath"/>。
/// </summary>
public sealed class EngineProfileInstallLayoutTests
{
    public static TheoryData<EngineType> AllEngines()
    {
        var data = new TheoryData<EngineType>();
        foreach (var t in System.Enum.GetValues<EngineType>()) data.Add(t);
        return data;
    }

    [Theory]
    [MemberData(nameof(AllEngines))]
    public void 判据与收敛前界面里拼出来的那份逐引擎相同(EngineType engine)
    {
        var profile = EngineProfile.Get(engine);

        // 收敛前 ImportConfirmDialog.LayoutDecidesTargetPath 的原式，原样抄在这里当对照。
        var before = profile.RootLayout != null || engine is EngineType.REEngine or EngineType.RageEngine;

        Assert.Equal(before, profile.LayoutDecidesInstallPath);
    }

    [Theory]
    [MemberData(nameof(AllEngines))]
    public void 自带布局规则的引擎不再声明游戏根布局(EngineType engine)
    {
        // RootLayout 非空会把整条导入分流到 RootLayoutImportPlanner，而且排在引擎自己的布局代码之前：
        // 两个都声明，自带的那套规则就永远跑不到了。
        var profile = EngineProfile.Get(engine);

        Assert.False(profile.HasOwnInstallLayout && profile.RootLayout != null,
            $"{engine} 同时声明了 HasOwnInstallLayout 与 RootLayout，只能留一个");
    }

    [Fact]
    public void 导入确认框不按引擎枚举做判断()
    {
        foreach (var file in new[] { "ImportConfirmDialog.xaml.cs", "ImportConfirmDialog.Preview.cs" })
        {
            var source = File.ReadAllText(Path.Combine(LanguageIntegrationTests.AppSource, "Views", file));
            var hits = Regex.Matches(source, @"\bEngineType\.[A-Z]\w*").Select(m => m.Value).Distinct().ToArray();

            Assert.True(hits.Length == 0,
                $"{file} 里出现了 {string.Join("、", hits)} —— 引擎之间的差别请写进 EngineProfile，"
                + "界面只读档案（导入服务读的是同一份，界面另列一份名单迟早对不上）");
        }
    }
}
