using System.Text;
using Meitou.Modding;
using Meitou.Simulation;

namespace UnintrusiveCharacterTitles;

/// <summary>
/// Entry point for Unintrusive Character Titles.
/// </summary>
public sealed class TitlesMod : IMod
{
    public void Initialize(ModContext context)
    {
        context.AddTranslations("character_titles");
        context.AddSystem(TitlesSystem.ModId, _ => new TitlesSystem(), SystemAnchor.End);
        context.AddUi(new TitlesUi(context));
        TitlesNetwork.Register(context);
        string tip = context.Tr("Set display-only prefixes, suffixes, or replacement titles for your characters");
        if (MpBridge.TryRegisterMeitouOverviewTabButton(
                context,
                4, // MeitouOverviewTab.Squads
                "titles",
                context.Tr("CHARACTER TITLES"),
                () => TitlesUi.IsOpen,
                TitlesUi.Toggle,
                tip,
                order: 0))
        {
            context.Log("MeitouUI Squads tab CHARACTER TITLES button registered.");
        }
        else if (MpBridge.TryRegisterMeitouUtilityPill(
                context,
                "titles",
                50,
                context.Tr("TITLES"),
                () => TitlesUi.IsOpen,
                TitlesUi.Toggle,
                tip))
        {
            context.Log("MeitouUI TITLES utility pill registered (fallback: overview tab hook unavailable).");
        }
        context.AddFrame(frame =>
        {
            TitlesNetwork.SyncFromSnapshot(frame.Snapshot);
        });
        context.AddConsoleCommand(
            "titles",
            "titles [open|close|list|set <name> <prefix>|<suffix>|<replace>|clear <name>]",
            "Open the Unintrusive Character Titles editor or inspect/set display titles.",
            cmd => RunConsole(cmd, context));
        context.Log("Unintrusive Character Titles loaded.");
    }

    /// <summary>
    /// Mod-to-mod entry point for external title mods (such as Fiefdom) to check whether this character has opted to suppress external job titles.
    /// Thread-safe and zero-allocation; works in both single-player and multiplayer replicas.
    /// </summary>
    public static bool ShouldSuppressExternalTitle(ulong lastingId) =>
        lastingId != 0
        && TitlesSystem.View.Rules.TryGetValue(lastingId, out var rule)
        && rule.IgnoresExternalTitles;

    /// <summary>
    /// Mod-to-mod entry point allowing other mods (such as Fiefdom) to open the Unintrusive Character Titles editor focused directly on one
    /// character by lasting id. Returns true when the character was found and the editor opened.
    /// </summary>
    public static bool OpenEditorForCharacter(ulong lastingId) => TitlesUi.OpenForCharacter(lastingId);

    /// <summary>
    /// Overload accepting a live <see cref="CharacterId"/> directly.
    /// </summary>
    public static bool OpenEditorForCharacterId(CharacterId characterId) => TitlesUi.OpenForCharacter(characterId);

    /// <summary>
    /// Mod-to-mod entry point for optional dependents (such as Dynamic Names) to assign a display title
    /// to any live character without mutating its base name.
    /// </summary>
    public bool SetCharacterTitle(World world, CharacterId id, string prefix, string suffix) =>
        world.SystemOf<TitlesSystem>() is { } sys && sys.SetTitleForMod(world, id, prefix, suffix);

    /// <summary>
    /// Publishes any pending title changes made via <see cref="SetCharacterTitle"/> on this tick.
    /// </summary>
    public void FlushTitles(World world) =>
        world.SystemOf<TitlesSystem>()?.FlushIfDirty(world);

    static string RunConsole(ConsoleCommandContext cmd, ModContext context)
    {
        string raw = string.Join(' ', cmd.Arguments).Trim();
        if (raw.Length == 0 || raw.Equals("open", StringComparison.OrdinalIgnoreCase))
        {
            TitlesUi.Open();
            return "Opened Unintrusive Character Titles.";
        }
        if (raw.Equals("close", StringComparison.OrdinalIgnoreCase))
        {
            TitlesUi.Close();
            return "Closed Unintrusive Character Titles.";
        }

        var view = TitlesSystem.View;
        if (raw.Equals("list", StringComparison.OrdinalIgnoreCase))
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Squads: {view.Squads.Count}, active rules: {view.Rules.Count}");
            foreach (var sq in view.Squads)
            {
                foreach (var m in sq.Members)
                {
                    if (view.Rules.TryGetValue(m.LastingId, out var r))
                        sb.AppendLine($"  [{sq.Name}] {m.RegularName} -> {r.Format(m.RegularName)} (places={r.Places})");
                    else
                        sb.AppendLine($"  [{sq.Name}] {m.RegularName}");
                }
            }
            return sb.ToString().TrimEnd();
        }

        if (raw.StartsWith("clear ", StringComparison.OrdinalIgnoreCase))
        {
            string who = raw[6..].Trim();
            var match = FindMember(view, who);
            if (match is null) return $"No player character matched '{who}'.";
            context.Enqueue(new SetTitlesCommand([match.LastingId], null) { Tick = cmd.Tick });
            return $"Queued clear for {match.RegularName}.";
        }

        if (raw.StartsWith("set ", StringComparison.OrdinalIgnoreCase))
        {
            string rest = raw[4..].Trim();
            int sp = rest.IndexOf(' ');
            if (sp <= 0) return "Usage: titles set <name> <prefix>|<suffix>|<replace>";
            string who = rest[..sp].Trim();
            string spec = rest[(sp + 1)..];
            var match = FindMember(view, who);
            if (match is null) return $"No player character matched '{who}'.";

            string[] parts = spec.Split('|');
            string prefix = parts.Length > 0 ? parts[0] : "";
            string suffix = parts.Length > 1 ? parts[1] : "";
            string replace = parts.Length > 2 ? parts[2] : "";
            var rule = TitleRule.Clean(prefix, suffix, replace, TitlePlaces.All);
            context.Enqueue(new SetTitlesCommand([match.LastingId], rule) { Tick = cmd.Tick });
            return $"Queued title for {match.RegularName}: {rule.Format(match.RegularName)}";
        }

        return "Usage: titles [open|close|list|set <name> <prefix>|<suffix>|<replace>|clear <name>]";
    }

    static MemberView? FindMember(TitlesSnapshot view, string query)
    {
        foreach (var sq in view.Squads)
        {
            foreach (var m in sq.Members)
            {
                if (m.RegularName.Equals(query, StringComparison.OrdinalIgnoreCase))
                    return m;
            }
        }
        foreach (var sq in view.Squads)
        {
            foreach (var m in sq.Members)
            {
                if (m.RegularName.Contains(query, StringComparison.OrdinalIgnoreCase))
                    return m;
            }
        }
        return null;
    }
}
