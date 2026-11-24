using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UEModManager.Localization;

namespace UEModManager.Tests.Views;

/// <summary>
/// 代码里交给 <see cref="UiText"/> 的中文文案必须有英文译文。
///
/// 事故原型：两条游戏支持分支合进 2.2.0 时带进来 190 多条没有译文的文案（v2.1.4 只缺 5 条），
/// 英文界面下新游戏的面板、提示、导入预览几乎全是中文。<see cref="UiText.Get(string)"/> 查不到译文时
/// 原样返回中文，不报错，所以没有任何测试会红 —— 只能靠这条守卫在合并时拦住。
///
/// 只认得出直接写在调用处的字面量；经变量传进去的文案（Core 里的拒收原因、去向说明等）扫不到。
/// </summary>
public sealed class UiTextCatalogGuardTests
{
    /// <summary>
    /// 已知还没补译文的文件及条数，只许减少不许增加。补完一个文件就把它从这里删掉。
    /// 现在是空的：所有文件都已补齐，新增文案必须同时带上译文，不要往这里加条目。
    /// 键是相对主程序源码根的路径，如 <c>["Views/XxxWindow.xaml.cs"] = 3</c>。
    /// </summary>
    private static readonly Dictionary<string, int> KnownGaps = new(StringComparer.OrdinalIgnoreCase);

    private const string Literal = "\"((?:[^\"\\\\]|\\\\.)*)\"";
    private static readonly Regex Plain = new(@"UiText\.(?:Get|Format)\(\s*" + Literal, RegexOptions.Compiled);
    private static readonly Regex Interpolated = new(@"UiText\.Interpolate\(\s*\$" + Literal, RegexOptions.Compiled);
    private static readonly Regex Chinese = new("[一-鿿]", RegexOptions.Compiled);

    [Fact]
    public void 交给UiText的中文字面量都有英文译文()
    {
        var root = LanguageIntegrationTests.AppSource;
        var problems = new List<string>();

        foreach (var path in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (relative.StartsWith("obj/") || relative.StartsWith("bin/")) continue;

            var source = File.ReadAllText(path);
            var missing = Plain.Matches(source).Select(m => Regex.Unescape(m.Groups[1].Value))
                .Concat(Interpolated.Matches(source).Select(m => Regex.Unescape(ToCompositeFormat(m.Groups[1].Value))))
                .Where(key => Chinese.IsMatch(key) && !UiText.HasEnglish(key))
                .Distinct()
                .ToList();

            var allowed = KnownGaps.GetValueOrDefault(relative);
            if (missing.Count > allowed)
                problems.Add($"{relative}：{missing.Count} 条没有英文译文（允许 {allowed} 条）\n    "
                             + string.Join("\n    ", missing));
            else if (missing.Count < allowed)
                problems.Add($"{relative}：只剩 {missing.Count} 条没有译文，请把 KnownGaps 里的 {allowed} 改小或删掉");
        }

        Assert.True(problems.Count == 0,
            "请在 UEModManager/Localization/en-US.json 里补上英文译文：\n" + string.Join("\n", problems));
    }

    [Theory]
    [InlineData("共 {count} 个", "共 {0} 个")]
    [InlineData("{a} 需要 {b}", "{0} 需要 {1}")]
    [InlineData("下载中 {p:P0}", "下载中 {0:P0}")]
    [InlineData("{x.Name}（{items.Count}）", "{0}（{1}）")]
    [InlineData("{{原样}} {n}", "{{原样}} {0}")]
    public void 内插字符串换算成的键与编译器一致(string interpolated, string expected)
        => Assert.Equal(expected, ToCompositeFormat(interpolated));

    /// <summary>
    /// 把 <c>$"..."</c> 的正文换算成 <see cref="FormattableString.Format"/> 给出的复合格式串：
    /// 每个内插洞按出现顺序编号，格式说明符（<c>:P0</c>）保留。
    /// </summary>
    private static string ToCompositeFormat(string body)
    {
        var result = new StringBuilder();
        var index = 0;
        for (var i = 0; i < body.Length; i++)
        {
            var c = body[i];
            if (c == '\\' && i + 1 < body.Length)
            {
                result.Append(c).Append(body[++i]);
                continue;
            }
            if (c != '{')
            {
                result.Append(c);
                continue;
            }
            if (i + 1 < body.Length && body[i + 1] == '{')
            {
                result.Append("{{");
                i++;
                continue;
            }

            var depth = 1;
            var end = i + 1;
            while (end < body.Length && depth > 0)
            {
                if (body[end] == '{') depth++;
                else if (body[end] == '}') depth--;
                end++;
            }

            var hole = body[(i + 1)..(end - 1)];
            result.Append('{').Append(index++).Append(FormatClause(hole)).Append('}');
            i = end - 1;
        }
        return result.ToString();
    }

    /// <summary>洞里顶层的 <c>,对齐</c> 或 <c>:格式</c>；三目运算符里的冒号不算。</summary>
    private static string FormatClause(string hole)
    {
        var depth = 0;
        for (var i = 0; i < hole.Length; i++)
        {
            var c = hole[i];
            if (c is '(' or '[') depth++;
            else if (c is ')' or ']') depth--;
            else if (c is ':' or ',' && depth == 0 && !hole[..i].Contains('?')) return hole[i..];
        }
        return string.Empty;
    }
}
