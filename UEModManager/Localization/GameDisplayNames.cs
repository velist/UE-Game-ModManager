using System.Collections.Generic;
using System.Linq;
using UEModManager.Services;
using UEModManager.Services.Games;

namespace UEModManager.Localization;

/// <summary>Display names only. Game configuration keys and custom names remain unchanged.</summary>
public static class GameDisplayNames
{
    // 英文名写在 GameRegistry 的条目里，这里不再另存一份
    private static readonly IReadOnlyDictionary<string, string> English =
        GameRegistry.All.ToDictionary(entry => entry.Name, entry => entry.EnglishName);

    public static string For(string name)
        => LanguageManager.IsEnglish && English.TryGetValue(name, out var displayName) ? displayName : name;
}
