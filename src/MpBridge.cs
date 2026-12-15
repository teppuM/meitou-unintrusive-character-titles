using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using Meitou.Modding;
using Meitou.Simulation;

namespace UnintrusiveCharacterTitles;

/// <summary>
/// Runtime bridge to MeitouClient 0.27.1+ multiplayer APIs so <c>UnintrusiveCharacterTitles.dll</c> stays compiled against stable
/// MeitouClient 0.27.0 and runs cleanly on both stable single-player releases and multiplayer nightlies.
/// </summary>
static class MpBridge
{
    internal readonly record struct SeatInfo(int Id, int FactionIndex, Func<int, bool> MayControl);

    static readonly bool s_available;
    static readonly PropertyInfo? s_worldPlayers;
    static readonly MethodInfo? s_rosterOf;
    static readonly MethodInfo? s_rosterSeatOf;
    static readonly PropertyInfo? s_seatId;
    static readonly PropertyInfo? s_seatFaction;
    static readonly PropertyInfo? s_seatMemberKey;
    static readonly PropertyInfo? s_pfIndex;
    static readonly PropertyInfo? s_pfExists;
    static readonly PropertyInfo? s_pfRoles;
    static readonly MethodInfo? s_rolesMayControl;
    static readonly PropertyInfo? s_snapViewer;
    static readonly PropertyInfo? s_viewerFaction;
    static readonly PropertyInfo? s_viewerMode;
    static readonly PropertyInfo? s_snapModExtras;
    static readonly PropertyInfo? s_blobKey;
    static readonly PropertyInfo? s_blobPayload;

    static readonly object s_emitLock = new();
    static ModuleBuilder? s_dynMod;
    static int s_proxySerial;

    public static bool Available => s_available;

    static MpBridge()
    {
        var sim = typeof(World).Assembly;
        s_worldPlayers = typeof(World).GetProperty("Players", BindingFlags.Public | BindingFlags.Instance);
        var pfType = sim.GetType("Meitou.Simulation.Player.PlayerFaction");
        var seatType = sim.GetType("Meitou.Simulation.Player.PlayerSeat");
        var rolesType = sim.GetType("Meitou.Simulation.Player.FactionRoles");
        var rosterType = s_worldPlayers?.PropertyType;

        if (s_worldPlayers is null || pfType is null || seatType is null || rolesType is null || rosterType is null)
        {
            s_available = false;
            return;
        }

        s_rosterOf = rosterType.GetMethod("Of", [typeof(int)]);
        s_rosterSeatOf = rosterType.GetMethod("SeatOf", [typeof(SimCommand)]);
        s_seatId = seatType.GetProperty("Id");
        s_seatFaction = seatType.GetProperty("Faction");
        s_seatMemberKey = seatType.GetProperty("MemberKey");
        s_pfIndex = pfType.GetProperty("Index");
        s_pfExists = pfType.GetProperty("Exists");
        s_pfRoles = pfType.GetProperty("Roles");
        s_rolesMayControl = rolesType.GetMethod("MayControl", [typeof(int), typeof(string)]);

        s_snapViewer = typeof(WorldSnapshot).GetProperty("Viewer");
        s_viewerFaction = s_snapViewer?.PropertyType.GetProperty("Faction");
        s_viewerMode = s_snapViewer?.PropertyType.GetProperty("Mode");
        s_snapModExtras = typeof(WorldSnapshot).GetProperty("ModExtras");
        var blobType = sim.GetType("Meitou.Simulation.Network.ModExtraBlob");
        if (blobType is not null)
        {
            s_blobKey = blobType.GetProperty("Key");
            s_blobPayload = blobType.GetProperty("Payload");
        }

        s_available = s_rosterOf is not null && s_rosterSeatOf is not null && s_seatId is not null && s_seatFaction is not null
            && s_pfIndex is not null && s_pfRoles is not null && s_rolesMayControl is not null;
    }

    public static bool IsHumanFaction(World world, int factionIndex)
    {
        if (factionIndex < 0) return false;
        if (factionIndex == world.Player.Faction) return true;
        if (!s_available) return false;
        var roster = s_worldPlayers!.GetValue(world);
        if (roster is null) return false;
        var pf = s_rosterOf!.Invoke(roster, [factionIndex]);
        return pf is not null && s_pfExists?.GetValue(pf) is true;
    }

    public static SeatInfo? TrySeatOf(World world, SimCommand command)
    {
        if (!s_available)
            return new SeatInfo(0, world.Player.Faction, static _ => true);

        var roster = s_worldPlayers!.GetValue(world);
        if (roster is null) return null;
        var seat = s_rosterSeatOf!.Invoke(roster, [command]);
        if (seat is null) return null;

        int id = (int)s_seatId!.GetValue(seat)!;
        var pf = s_seatFaction!.GetValue(seat)!;
        int fIdx = (int)s_pfIndex!.GetValue(pf)!;
        if (id == 0) return new SeatInfo(0, fIdx, static _ => true);

        var roles = s_pfRoles!.GetValue(pf)!;
        string key = (string)s_seatMemberKey!.GetValue(seat)!;
        return new SeatInfo(id, fIdx, sqId => (bool)s_rolesMayControl!.Invoke(roles, [sqId, key])!);
    }

    public static bool MayControlCharacter(World world, SeatInfo seat, CharacterId id)
    {
        if (id.IsNone || !world.Characters.TryResolveNext(id, out int slot)) return false;
        if (world.Characters.Cold(slot) is not { } cold) return false;
        if (cold.Faction != seat.FactionIndex) return false;
        return seat.Id == 0 || seat.MayControl(cold.SquadId);
    }

    public static int ViewerFaction(WorldSnapshot snapshot)
    {
        if (!s_available || s_snapViewer is null || s_viewerFaction is null) return -1;
        var viewer = s_snapViewer.GetValue(snapshot);
        return viewer is null ? -1 : (int)s_viewerFaction.GetValue(viewer)!;
    }

    /// <summary>
    /// True when the snapshot is from a Free Clans session (PlayerMode == 1); false in single-player or Shared Co-op.
    /// </summary>
    public static bool IsFreeClans(WorldSnapshot snapshot)
    {
        if (!s_available || s_snapViewer is null || s_viewerMode is null) return false;
        var viewer = s_snapViewer.GetValue(snapshot);
        return viewer is not null && Convert.ToInt32(s_viewerMode.GetValue(viewer)) != 0;
    }

    /// <summary>
    /// Registers a button in the MeitouUI Overview tab toolbar (PR #2555+) via reflection so the mod stays compiled against stable 0.27.0.
    /// <paramref name="tabValue"/> matches <c>MeitouOverviewTab</c> (<c>4</c> = <c>Squads</c>).
    /// </summary>
    public static bool TryRegisterMeitouOverviewTabButton(ModContext context, int tabValue, string id, string label, Func<bool> isActive, Action onClick, string tooltip, int order = 0)
    {
        try
        {
            var uiProp = typeof(ModContext).GetProperty("MeitouUi", BindingFlags.Public | BindingFlags.Instance);
            var meitouUi = uiProp?.GetValue(context);
            if (meitouUi is null) return false;

            var addBtn = meitouUi.GetType().GetMethod("AddOverviewTabButton", BindingFlags.Public | BindingFlags.Instance);
            if (addBtn is null) return false;

            var pars = addBtn.GetParameters();
            if (pars.Length < 5) return false;

            object tabEnum = Enum.ToObject(pars[0].ParameterType, tabValue);
            var isActiveType = pars[3].ParameterType;
            var onClickType = pars[4].ParameterType;
            var ctxType = onClickType.GetGenericArguments()[0];

            var pCtx1 = System.Linq.Expressions.Expression.Parameter(ctxType, "ctx");
            var activeDel = System.Linq.Expressions.Expression.Lambda(
                isActiveType,
                System.Linq.Expressions.Expression.Invoke(System.Linq.Expressions.Expression.Constant(isActive)),
                pCtx1).Compile();

            var pCtx2 = System.Linq.Expressions.Expression.Parameter(ctxType, "ctx");
            var clickDel = System.Linq.Expressions.Expression.Lambda(
                onClickType,
                System.Linq.Expressions.Expression.Invoke(System.Linq.Expressions.Expression.Constant(onClick)),
                pCtx2).Compile();

            object?[] invokeArgs = new object?[pars.Length];
            invokeArgs[0] = tabEnum;
            invokeArgs[1] = id;
            invokeArgs[2] = label;
            invokeArgs[3] = activeDel;
            invokeArgs[4] = clickDel;
            if (pars.Length > 5) invokeArgs[5] = tooltip;
            if (pars.Length > 6) invokeArgs[6] = order;
            for (int i = 7; i < pars.Length; i++)
                invokeArgs[i] = pars[i].HasDefaultValue ? pars[i].DefaultValue : null;

            addBtn.Invoke(meitouUi, invokeArgs);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Registers a clickable utility pill above the MeitouUI Command Dock (0.27.1+, ModApi 7+) via reflection so the mod stays compiled against
    /// stable 0.27.0. Uses <c>AddUtilityPill</c> (actively rendered by <c>HudComposer.DrawUtilityPills</c>).
    /// </summary>
    public static bool TryRegisterMeitouUtilityPill(ModContext context, string id, int order, string label, Func<bool> isActive, Action onClick, string tooltip)
    {
        try
        {
            var uiProp = typeof(ModContext).GetProperty("MeitouUi", BindingFlags.Public | BindingFlags.Instance);
            var meitouUi = uiProp?.GetValue(context);
            if (meitouUi is null) return false;

            var addPill = meitouUi.GetType().GetMethod("AddUtilityPill", BindingFlags.Public | BindingFlags.Instance);
            if (addPill is null) return false;

            var pars = addPill.GetParameters();
            if (pars.Length < 3) return false;

            var delType = pars[2].ParameterType;
            var genArgs = delType.GetGenericArguments();
            if (genArgs.Length != 3) return false;

            var ctxType = genArgs[0];
            var canvasType = genArgs[1];
            var rectType = genArgs[2];
            var btnMethod = canvasType.GetMethod("Button", BindingFlags.Public | BindingFlags.Instance);
            if (btnMethod is null) return false;

            var pCtx = System.Linq.Expressions.Expression.Parameter(ctxType, "ctx");
            var pCanvas = System.Linq.Expressions.Expression.Parameter(canvasType, "ui");
            var pRect = System.Linq.Expressions.Expression.Parameter(rectType, "rect");

            var callActive = System.Linq.Expressions.Expression.Invoke(System.Linq.Expressions.Expression.Constant(isActive));
            var callBtn = System.Linq.Expressions.Expression.Call(
                pCanvas,
                btnMethod,
                System.Linq.Expressions.Expression.Constant(id),
                pRect,
                System.Linq.Expressions.Expression.Constant(label),
                callActive,
                System.Linq.Expressions.Expression.Constant(false),
                System.Linq.Expressions.Expression.Constant(false),
                System.Linq.Expressions.Expression.Constant(tooltip, typeof(string)));
            var callClick = System.Linq.Expressions.Expression.IfThen(
                callBtn,
                System.Linq.Expressions.Expression.Invoke(System.Linq.Expressions.Expression.Constant(onClick)));

            var del = System.Linq.Expressions.Expression.Lambda(delType, callClick, pCtx, pCanvas, pRect).Compile();
            addPill.Invoke(meitouUi, [id, order, del]);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static byte[]? FindModExtraPayload(WorldSnapshot snapshot, string key)
    {
        if (!s_available || s_snapModExtras is null || s_blobKey is null || s_blobPayload is null) return null;
        if (s_snapModExtras.GetValue(snapshot) is not IEnumerable blobs) return null;
        foreach (var b in blobs)
        {
            if ((string)s_blobKey.GetValue(b)! == key)
                return (byte[])s_blobPayload.GetValue(b)!;
        }
        return null;
    }

    static ModuleBuilder GetDynModule()
    {
        if (s_dynMod is not null) return s_dynMod;
        var ab = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("UnintrusiveCharacterTitles.MpCodecs.Dynamic"), AssemblyBuilderAccess.Run);
        s_dynMod = ab.DefineDynamicModule("Main");
        return s_dynMod;
    }

    public static bool TryRegisterCommand<T>(ModContext context, string name, Action<BinaryWriter, T> write, Func<BinaryReader, long, T> read,
        Func<World, T, bool> allow) where T : SimCommand
    {
        var sim = typeof(World).Assembly;
        var ifaceOpen = sim.GetType("Meitou.Simulation.Network.ICommandCodec`1");
        var regOpen = typeof(ModContext).GetMethod("RegisterCommand");
        if (ifaceOpen is null || regOpen is null) return false;

        lock (s_emitLock)
        {
            var iface = ifaceOpen.MakeGenericType(typeof(T));
            var mod = GetDynModule();
            var tb = mod.DefineType($"UnintrusiveCharacterTitles.CmdCodecProxy_{++s_proxySerial}", TypeAttributes.Public | TypeAttributes.Sealed, typeof(object), [iface]);
            var fWrite = tb.DefineField("_w", typeof(Action<BinaryWriter, T>), FieldAttributes.Private | FieldAttributes.InitOnly);
            var fRead = tb.DefineField("_r", typeof(Func<BinaryReader, long, T>), FieldAttributes.Private | FieldAttributes.InitOnly);

            var ctor = tb.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, [typeof(Action<BinaryWriter, T>), typeof(Func<BinaryReader, long, T>)]);
            var cil = ctor.GetILGenerator();
            cil.Emit(OpCodes.Ldarg_0);
            cil.Emit(OpCodes.Call, typeof(object).GetConstructor(Type.EmptyTypes)!);
            cil.Emit(OpCodes.Ldarg_0);
            cil.Emit(OpCodes.Ldarg_1);
            cil.Emit(OpCodes.Stfld, fWrite);
            cil.Emit(OpCodes.Ldarg_0);
            cil.Emit(OpCodes.Ldarg_2);
            cil.Emit(OpCodes.Stfld, fRead);
            cil.Emit(OpCodes.Ret);

            var mWrite = tb.DefineMethod("Write", MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.NewSlot,
                typeof(void), [typeof(BinaryWriter), typeof(T)]);
            var wil = mWrite.GetILGenerator();
            wil.Emit(OpCodes.Ldarg_0);
            wil.Emit(OpCodes.Ldfld, fWrite);
            wil.Emit(OpCodes.Ldarg_1);
            wil.Emit(OpCodes.Ldarg_2);
            wil.Emit(OpCodes.Callvirt, typeof(Action<BinaryWriter, T>).GetMethod("Invoke")!);
            wil.Emit(OpCodes.Ret);
            tb.DefineMethodOverride(mWrite, iface.GetMethod("Write")!);

            var mRead = tb.DefineMethod("Read", MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.NewSlot,
                typeof(T), [typeof(BinaryReader), typeof(long)]);
            var ril = mRead.GetILGenerator();
            ril.Emit(OpCodes.Ldarg_0);
            ril.Emit(OpCodes.Ldfld, fRead);
            ril.Emit(OpCodes.Ldarg_1);
            ril.Emit(OpCodes.Ldarg_2);
            ril.Emit(OpCodes.Callvirt, typeof(Func<BinaryReader, long, T>).GetMethod("Invoke")!);
            ril.Emit(OpCodes.Ret);
            tb.DefineMethodOverride(mRead, iface.GetMethod("Read")!);

            var proxy = Activator.CreateInstance(tb.CreateType()!, write, read)!;
            regOpen.MakeGenericMethod(typeof(T)).Invoke(context, [name, proxy, allow]);
            return true;
        }
    }

    public static bool TryRegisterSnapshotExtra<T>(ModContext context, string name, Action<BinaryWriter, T> write, Func<BinaryReader, T> read)
        where T : class
    {
        var sim = typeof(World).Assembly;
        var ifaceOpen = sim.GetType("Meitou.Simulation.Network.ISnapshotExtraCodec`1");
        var regOpen = typeof(ModContext).GetMethod("RegisterSnapshotExtra");
        if (ifaceOpen is null || regOpen is null) return false;

        lock (s_emitLock)
        {
            var iface = ifaceOpen.MakeGenericType(typeof(T));
            var mod = GetDynModule();
            var tb = mod.DefineType($"UnintrusiveCharacterTitles.ExtraCodecProxy_{++s_proxySerial}", TypeAttributes.Public | TypeAttributes.Sealed, typeof(object), [iface]);
            var fWrite = tb.DefineField("_w", typeof(Action<BinaryWriter, T>), FieldAttributes.Private | FieldAttributes.InitOnly);
            var fRead = tb.DefineField("_r", typeof(Func<BinaryReader, T>), FieldAttributes.Private | FieldAttributes.InitOnly);

            var ctor = tb.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, [typeof(Action<BinaryWriter, T>), typeof(Func<BinaryReader, T>)]);
            var cil = ctor.GetILGenerator();
            cil.Emit(OpCodes.Ldarg_0);
            cil.Emit(OpCodes.Call, typeof(object).GetConstructor(Type.EmptyTypes)!);
            cil.Emit(OpCodes.Ldarg_0);
            cil.Emit(OpCodes.Ldarg_1);
            cil.Emit(OpCodes.Stfld, fWrite);
            cil.Emit(OpCodes.Ldarg_0);
            cil.Emit(OpCodes.Ldarg_2);
            cil.Emit(OpCodes.Stfld, fRead);
            cil.Emit(OpCodes.Ret);

            var mWrite = tb.DefineMethod("Write", MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.NewSlot,
                typeof(void), [typeof(BinaryWriter), typeof(T)]);
            var wil = mWrite.GetILGenerator();
            wil.Emit(OpCodes.Ldarg_0);
            wil.Emit(OpCodes.Ldfld, fWrite);
            wil.Emit(OpCodes.Ldarg_1);
            wil.Emit(OpCodes.Ldarg_2);
            wil.Emit(OpCodes.Callvirt, typeof(Action<BinaryWriter, T>).GetMethod("Invoke")!);
            wil.Emit(OpCodes.Ret);
            tb.DefineMethodOverride(mWrite, iface.GetMethod("Write")!);

            var mRead = tb.DefineMethod("Read", MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.NewSlot,
                typeof(T), [typeof(BinaryReader)]);
            var ril = mRead.GetILGenerator();
            ril.Emit(OpCodes.Ldarg_0);
            ril.Emit(OpCodes.Ldfld, fRead);
            ril.Emit(OpCodes.Ldarg_1);
            ril.Emit(OpCodes.Callvirt, typeof(Func<BinaryReader, T>).GetMethod("Invoke")!);
            ril.Emit(OpCodes.Ret);
            tb.DefineMethodOverride(mRead, iface.GetMethod("Read")!);

            var proxy = Activator.CreateInstance(tb.CreateType()!, write, read)!;
            regOpen.MakeGenericMethod(typeof(T)).Invoke(context, [name, proxy]);
            return true;
        }
    }
}
