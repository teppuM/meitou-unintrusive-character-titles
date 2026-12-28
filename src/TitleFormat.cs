using Meitou.Localisation;

namespace UnintrusiveCharacterTitles;

/// <summary>
/// How a character's custom title appears in dialogue, speech bubbles, and spoken name tokens (<see cref="ShownPlace.Dialogue"/>).
/// Stored inside <see cref="TitlePlaces"/>, so saves and the network format are the same as before the choice existed.
/// </summary>
public enum TitleDialogueMode : byte
{
    /// <summary>The full formatted title.</summary>
    Full = 0,

    /// <summary>Everything up to and including the name, dropping what follows it.</summary>
    PrefixOnly = 1,

    /// <summary>The character's regular name alone.</summary>
    NameOnly = 2,
}

/// <summary>
/// Which display places a character's custom title formatting applies to.
/// </summary>
[Flags]
public enum TitlePlaces : ushort
{
    None = 0,
    Label = 1 << 0,
    Squad = 1 << 1,
    Panel = 1 << 2,
    Window = 1 << 3,
    Tooltip = 1 << 4,
    Menu = 1 << 5,
    Notice = 1 << 6,
    Dialogue = 1 << 7,
    All = Label | Squad | Panel | Window | Tooltip | Menu | Notice | Dialogue,
    /// <summary>
    /// Per-character flag: when set, external job title mods (such as Fiefdom) hide their job title on this character so only this rule shows.
    /// </summary>
    IgnoreExternalTitles = 1 << 8,
    /// <summary>
    /// With <see cref="Dialogue"/> set: only the part up to the name is spoken (<see cref="TitleDialogueMode.PrefixOnly"/>). Means nothing without it.
    /// </summary>
    DialoguePrefixOnly = 1 << 9,
    /// <summary>The seven places with an on/off checkbox; dialogue has its own three-way choice.</summary>
    NonDialogue = All & ~Dialogue,
    ValidMask = All | IgnoreExternalTitles | DialoguePrefixOnly,
}

/// <summary>
/// Display-only formatting rule for one player character's name.
/// When <see cref="Replace"/> is non-empty it takes precedence over <see cref="Prefix"/> and <see cref="Suffix"/>,
/// replacing <c>{$n}</c> with the character's regular name.
/// </summary>
public sealed record TitleRule(string Prefix, string Suffix, string Replace, TitlePlaces Places)
{
    public const int MaxFieldLength = 64;
    public const string NameToken = "{$n}";

    public bool IsEmpty => Prefix.Length == 0 && Suffix.Length == 0 && Replace.Length == 0;

    public bool IgnoresExternalTitles => (Places & TitlePlaces.IgnoreExternalTitles) != 0;

    public bool HasEffect => (!IsEmpty && (Places & TitlePlaces.All) != TitlePlaces.None) || IgnoresExternalTitles;

    public TitleDialogueMode DialogueMode => DialogueModeOf(Places);

    public static TitleDialogueMode DialogueModeOf(TitlePlaces places) =>
        (places & TitlePlaces.Dialogue) == 0 ? TitleDialogueMode.NameOnly
        : (places & TitlePlaces.DialoguePrefixOnly) != 0 ? TitleDialogueMode.PrefixOnly
        : TitleDialogueMode.Full;

    public static TitlePlaces WithDialogueMode(TitlePlaces places, TitleDialogueMode mode) =>
        (places & ~(TitlePlaces.Dialogue | TitlePlaces.DialoguePrefixOnly)) | mode switch
        {
            TitleDialogueMode.NameOnly => TitlePlaces.None,
            TitleDialogueMode.PrefixOnly => TitlePlaces.Dialogue | TitlePlaces.DialoguePrefixOnly,
            _ => TitlePlaces.Dialogue,
        };

    public static TitleRule Clean(string? prefix, string? suffix, string? replace, TitlePlaces places) =>
        new(
            Clamp(prefix),
            Clamp(suffix),
            Clamp(replace),
            places & TitlePlaces.ValidMask);

    static string Clamp(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        string cleaned = value.Replace("\r", "").Replace("\n", "");
        return cleaned.Length <= MaxFieldLength ? cleaned : cleaned[..MaxFieldLength];
    }

    /// <summary>
    /// Whether this rule decides the name at <paramref name="place"/>. Always so in dialogue ("Name only" included).
    /// When Fiefdom assigns an active job title for <paramref name="place"/>, Fiefdom's title takes precedence unless
    /// <see cref="IgnoresExternalTitles"/> is explicitly enabled on this character.
    /// </summary>
    public bool AppliesTo(ShownPlace place) => place switch
    {
        ShownPlace.Label => (Places & TitlePlaces.Label) != 0,
        ShownPlace.Squad => (Places & TitlePlaces.Squad) != 0,
        ShownPlace.Panel => (Places & TitlePlaces.Panel) != 0,
        ShownPlace.Window => (Places & TitlePlaces.Window) != 0,
        ShownPlace.Tooltip => (Places & TitlePlaces.Tooltip) != 0,
        ShownPlace.Menu => (Places & TitlePlaces.Menu) != 0,
        ShownPlace.Notice => (Places & TitlePlaces.Notice) != 0,
        ShownPlace.Dialogue => true,
        ShownPlace.Unknown => (Places & TitlePlaces.All) == TitlePlaces.All,
        _ => false,
    };

    public string Format(string regularName)
    {
        if (IsEmpty) return regularName;
        if (Replace.Length > 0)
            return Replace.Replace(NameToken, regularName, StringComparison.OrdinalIgnoreCase);

        string pre = Prefix.Length > 0 && AlreadyStartsWithTitle(regularName, Prefix) ? "" : Prefix;
        string suf = Suffix.Length > 0 && AlreadyEndsWithTitle(regularName, Suffix) ? "" : Suffix;
        return pre.Length == 0 && suf.Length == 0 ? regularName : string.Concat(pre, regularName, suf);
    }

    /// <summary>
    /// <paramref name="name"/> as spoken in dialogue under <see cref="DialogueMode"/>. "Prefix only" cuts a <see cref="Replace"/> template right after
    /// its first <c>{$n}</c>; a template without one is an alias and is spoken whole.
    /// </summary>
    public string FormatDialogue(string name)
    {
        if (IsEmpty || DialogueMode == TitleDialogueMode.NameOnly) return name;
        if (DialogueMode == TitleDialogueMode.Full) return Format(name);
        if (Replace.Length == 0) return (this with { Suffix = "" }).Format(name);
        int at = Replace.IndexOf(NameToken, StringComparison.OrdinalIgnoreCase);
        return at < 0 ? Replace : string.Concat(Replace.AsSpan(0, at), name);
    }

    /// <summary>
    /// <paramref name="name"/> as shown at <paramref name="place"/>, or null when this rule leaves it as it is.
    /// </summary>
    public string? FormatAt(string name, ShownPlace place)
    {
        if (IsEmpty || !AppliesTo(place)) return null;
        string shown = place == ShownPlace.Dialogue ? FormatDialogue(name) : Format(name);
        return string.Equals(shown, name, StringComparison.Ordinal) ? null : shown;
    }

    static bool IsBoundaryChar(char c) => char.IsWhiteSpace(c) || c is '-' or '\'' or ',' or '.' or ':' or ';';

    static bool AlreadyStartsWithTitle(string name, string prefix)
    {
        var token = prefix.AsSpan().Trim();
        if (token.IsEmpty) return false;
        var span = name.AsSpan().TrimStart();
        if (span.Length < token.Length || !span.StartsWith(token, StringComparison.OrdinalIgnoreCase)) return false;
        return span.Length == token.Length || IsBoundaryChar(span[token.Length]);
    }

    static bool AlreadyEndsWithTitle(string name, string suffix)
    {
        var token = suffix.AsSpan().Trim();
        if (token.IsEmpty) return false;
        var span = name.AsSpan().TrimEnd();
        if (span.Length < token.Length || !span.EndsWith(token, StringComparison.OrdinalIgnoreCase)) return false;
        return span.Length == token.Length || IsBoundaryChar(span[span.Length - token.Length - 1]);
    }

    public static readonly (TitlePlaces Flag, string ShortLabel, string Description)[] AllPlaces =
    [
        (TitlePlaces.Label, "Overhead label", "Name floating above the character in the world"),
        (TitlePlaces.Squad, "Squad bar & lists", "Squad bar portraits and the Squads management window"),
        (TitlePlaces.Panel, "Character panels", "Status panel, inventory, stats, and jobs"),
        (TitlePlaces.Window, "Other windows", "Trade, crafting, faction, and other windows"),
        (TitlePlaces.Tooltip, "Tooltips", "Item owner and crafter tooltips"),
        (TitlePlaces.Menu, "Right-click menu", "Right-click context menu title"),
        (TitlePlaces.Notice, "Notices & log", "Notices, world floaters, and the event log"),
    ];

    public static readonly (TitleDialogueMode Mode, string Label, string Description)[] AllDialogueModes =
    [
        (TitleDialogueMode.Full, "Full", "Dialogue and speech bubbles use the full title"),
        (TitleDialogueMode.PrefixOnly, "Prefix only", "Dialogue and speech bubbles use everything up to the name and drop the rest"),
        (TitleDialogueMode.NameOnly, "Name only", "Dialogue and speech bubbles use the regular name alone"),
    ];
}
