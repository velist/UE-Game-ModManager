using System;

namespace UEModManager.Services.Vfs
{
    /// <summary>
    /// 相对路径通配符匹配。纯函数。
    ///
    /// 支持 <c>*</c>（段内任意字符）、<c>?</c>（段内单个字符）、<c>**</c>（零到多个整段）；
    /// 大小写不敏感（Windows 路径），<c>/</c> 与 <c>\</c> 等价。
    /// 例：<c>bin/x64/*.dll</c>、<c>red4ext/**</c>、<c>**/skse64_*.dll</c>。
    /// </summary>
    public static class PathGlob
    {
        public static bool IsMatch(string pattern, string relativePath)
        {
            ArgumentNullException.ThrowIfNull(pattern);
            ArgumentNullException.ThrowIfNull(relativePath);
            return MatchSegments(Split(pattern), 0, Split(relativePath), 0);
        }

        private static string[] Split(string path)
            => path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);

        private static bool MatchSegments(string[] pattern, int pi, string[] path, int si)
        {
            while (pi < pattern.Length)
            {
                if (pattern[pi] == "**")
                {
                    // 连续的 ** 等价于一个。
                    while (pi < pattern.Length && pattern[pi] == "**") pi++;
                    if (pi == pattern.Length) return true;
                    for (var k = si; k < path.Length; k++)
                    {
                        if (MatchSegments(pattern, pi, path, k)) return true;
                    }
                    return false;
                }

                if (si >= path.Length || !MatchSegment(pattern[pi], path[si])) return false;
                pi++;
                si++;
            }
            return si == path.Length;
        }

        private static bool MatchSegment(string pattern, string text)
        {
            int p = 0, t = 0, star = -1, mark = 0;
            while (t < text.Length)
            {
                if (p < pattern.Length && (pattern[p] == '?' || CharEquals(pattern[p], text[t])))
                {
                    p++;
                    t++;
                }
                else if (p < pattern.Length && pattern[p] == '*')
                {
                    star = p++;
                    mark = t;
                }
                else if (star >= 0)
                {
                    p = star + 1;
                    t = ++mark;
                }
                else
                {
                    return false;
                }
            }
            while (p < pattern.Length && pattern[p] == '*') p++;
            return p == pattern.Length;
        }

        private static bool CharEquals(char a, char b)
            => char.ToUpperInvariant(a) == char.ToUpperInvariant(b);
    }
}
