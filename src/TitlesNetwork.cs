using System.Collections.Frozen;
using Meitou.Modding;
using Meitou.Simulation;

namespace UnintrusiveCharacterTitles;

/// <summary>
/// Registers Unintrusive Character Titles' networked command and snapshot extra on MeitouClient 0.27.1+ via <see cref="MpBridge"/>.
/// </summary>
static class TitlesNetwork
{
    const string ExtraKey = TitlesSystem.ModId + ":view";
    const int MaxTargets = 256;
    const int MaxRules = 16384;
    const int MaxSquads = 512;

    static TitlesSnapshot? s_lastExtraRef;
    static byte[]? s_lastPayload;
    static int s_lastViewerFaction = int.MinValue;
    static TitlesSnapshot? s_cachedWriteSnap;
    static byte[]? s_cachedWriteBytes;

    public static void Register(ModContext context)
    {
        if (!MpBridge.Available) return;

        bool ok = true;
        ok &= MpBridge.TryRegisterCommand<SetTitlesCommand>(context, "set-titles", WriteCommand, ReadCommand, AllowCommand);
        ok &= MpBridge.TryRegisterSnapshotExtra<TitlesSnapshot>(context, "view", WriteView, ReadView);
        if (ok) context.Log("multiplayer bridge active (1 command + view registered)");
    }

    public static void SyncFromSnapshot(WorldSnapshot snapshot)
    {
        // Only overwrite TitlesSystem.View from network extras when the snapshot actually carries a replicated extra (different from local host View).
        int viewerFaction = MpBridge.ViewerFaction(snapshot);
        bool freeClans = MpBridge.IsFreeClans(snapshot);
        if (snapshot.Extra<TitlesSnapshot>() is { } extra)
        {
            if (ReferenceEquals(extra, TitlesSystem.View)) return;
            if (ReferenceEquals(extra, s_lastExtraRef) && viewerFaction == s_lastViewerFaction) return;
            ApplyReplicaView(extra, viewerFaction, freeClans);
            s_lastExtraRef = extra;
            s_lastViewerFaction = viewerFaction;
            return;
        }

        var payload = MpBridge.FindModExtraPayload(snapshot, ExtraKey);
        if (payload is null) return;
        if (ReferenceEquals(payload, s_lastPayload) && viewerFaction == s_lastViewerFaction) return;

        try
        {
            using var ms = new MemoryStream(payload, writable: false);
            using var br = new BinaryReader(ms);
            ApplyReplicaView(ReadView(br), viewerFaction, freeClans);
            s_lastPayload = payload;
            s_lastViewerFaction = viewerFaction;
        }
        catch
        {
            // Ignore malformed payload
        }
    }

    static void ApplyReplicaView(TitlesSnapshot full, int viewerFaction, bool freeClans)
    {
        if (freeClans && viewerFaction >= 0)
        {
            var ownSquads = full.Squads.Where(s => s.FactionIndex < 0 || s.FactionIndex == viewerFaction).ToArray();
            full = full with { Squads = ownSquads };
        }
        TitlesSystem.View = full;
    }

    static bool AllowCommand(World world, SetTitlesCommand cmd)
    {
        if (cmd.LastingIds.Count == 0 || cmd.LastingIds.Count > MaxTargets) return false;
        if (MpBridge.TrySeatOf(world, cmd) is not { } seat) return false;
        foreach (ulong lid in cmd.LastingIds)
        {
            if (lid == 0) continue;
            var cid = world.LastingIds.Find(new LastingId(lid));
            if (MpBridge.MayControlCharacter(world, seat, cid)) return true;
        }
        return false;
    }

    static void WriteCommand(BinaryWriter w, SetTitlesCommand cmd)
    {
        int n = Math.Min(cmd.LastingIds.Count, MaxTargets);
        w.Write(n);
        for (int i = 0; i < n; i++) w.Write(cmd.LastingIds[i]);
        if (cmd.Rule is { } r)
        {
            w.Write(true);
            w.Write(r.Prefix);
            w.Write(r.Suffix);
            w.Write(r.Replace);
            w.Write((ushort)r.Places);
        }
        else
        {
            w.Write(false);
        }
    }

    static SetTitlesCommand ReadCommand(BinaryReader r, long tick)
    {
        int n = Math.Clamp(r.ReadInt32(), 0, MaxTargets);
        var ids = new ulong[n];
        for (int i = 0; i < n; i++) ids[i] = r.ReadUInt64();
        TitleRule? rule = null;
        if (r.ReadBoolean())
        {
            string prefix = r.ReadString();
            string suffix = r.ReadString();
            string replace = r.ReadString();
            var places = (TitlePlaces)r.ReadUInt16();
            rule = TitleRule.Clean(prefix, suffix, replace, places);
        }
        return new SetTitlesCommand(ids, rule) { Tick = tick };
    }

    static void WriteView(BinaryWriter w, TitlesSnapshot view)
    {
        if (ReferenceEquals(view, s_cachedWriteSnap) && s_cachedWriteBytes is { } cached)
        {
            w.Write(cached);
            return;
        }

        using var ms = new MemoryStream(512);
        using (var bw = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            bw.Write((byte)1);
            bw.Write(view.Revision);
            bw.Write(view.ActiveSquadId);
            bw.Write(Math.Min(view.Rules.Count, MaxRules));
            int rc = 0;
            foreach (var (lid, rule) in view.Rules)
            {
                if (++rc > MaxRules) break;
                bw.Write(lid);
                bw.Write(rule.Prefix);
                bw.Write(rule.Suffix);
                bw.Write(rule.Replace);
                bw.Write((ushort)rule.Places);
            }
            int sc = Math.Min(view.Squads.Count, MaxSquads);
            bw.Write(sc);
            for (int i = 0; i < sc; i++)
            {
                var sq = view.Squads[i];
                bw.Write(sq.SquadId);
                bw.Write(sq.FactionIndex);
                bw.Write(sq.Name);
                int mc = Math.Min(sq.Members.Count, MaxTargets);
                bw.Write(mc);
                for (int j = 0; j < mc; j++)
                {
                    var m = sq.Members[j];
                    bw.Write(m.LastingId);
                    bw.Write(m.CharacterId.Slot);
                    bw.Write(m.CharacterId.Generation);
                    bw.Write(m.RegularName);
                }
            }
        }
        var bytes = ms.ToArray();
        s_cachedWriteSnap = view;
        s_cachedWriteBytes = bytes;
        w.Write(bytes);
    }

    static TitlesSnapshot ReadView(BinaryReader r)
    {
        _ = r.ReadByte();
        long rev = r.ReadInt64();
        int activeSquad = r.ReadInt32();
        int rc = Math.Clamp(r.ReadInt32(), 0, MaxRules);
        var rules = new Dictionary<ulong, TitleRule>(rc);
        for (int i = 0; i < rc; i++)
        {
            ulong lid = r.ReadUInt64();
            string prefix = r.ReadString();
            string suffix = r.ReadString();
            string replace = r.ReadString();
            var places = (TitlePlaces)r.ReadUInt16();
            rules[lid] = new TitleRule(prefix, suffix, replace, places);
        }
        int sc = Math.Clamp(r.ReadInt32(), 0, MaxSquads);
        var squads = new SquadRosterView[sc];
        for (int i = 0; i < sc; i++)
        {
            int sid = r.ReadInt32();
            int fIdx = r.ReadInt32();
            string name = r.ReadString();
            int mc = Math.Clamp(r.ReadInt32(), 0, MaxTargets);
            var members = new MemberView[mc];
            for (int j = 0; j < mc; j++)
            {
                ulong lid = r.ReadUInt64();
                var cid = new CharacterId(r.ReadInt32(), r.ReadInt32());
                string rname = r.ReadString();
                members[j] = new MemberView(lid, cid, rname, sid);
            }
            squads[i] = new SquadRosterView(sid, name, members, fIdx);
        }
        return new TitlesSnapshot(
            rev,
            rules.Count == 0 ? FrozenDictionary<ulong, TitleRule>.Empty : rules.ToFrozenDictionary(),
            squads,
            activeSquad);
    }
}
