using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui;
using Meitou.Localisation;
using Meitou.Modding;
using Meitou.Simulation;

namespace UnintrusiveCharacterTitles;

/// <summary>
/// Interface for Unintrusive Character Titles:
/// injects a "CHARACTER TITLES" button beside NEW SQUAD in the Squads management tab,
/// registers the display-only text formatter via <see cref="UiRegistration.AddText"/>,
/// and provides a compact overlay window for editing Prefix, Suffix, Replace ({$n}),
/// display-place checkboxes, and "Also apply to:" squadmate checkboxes.
/// </summary>
public sealed class TitlesUi(ModContext modContext) : IUiExtension
{
    public string Id => TitlesSystem.ModId;

    static readonly Vector4 Ink = new(0.86f, 0.82f, 0.71f, 1f);
    static readonly Vector4 Bright = new(0.96f, 0.91f, 0.78f, 1f);
    static readonly Vector4 Lit = new(1.00f, 0.85f, 0.45f, 1f);
    static readonly Vector4 Dim = new(0.61f, 0.58f, 0.49f, 1f);
    static readonly Vector4 Good = new(0.62f, 0.84f, 0.52f, 1f);

    sealed record Keys(
        string Panel, string Card, string HeaderBar, string PreviewCard,
        string TitleLeft, string Text, string TextBright, string TextGold, string Note, string NoteRight, string StatusText,
        string Input, string Button, string ButtonChosen, string CheckOn, string CheckOff,
        string RowNormal, string RowSelected, string SquadTabButton,
        string Backdrop, string Do, string TextDo, Func<string, string> Node);

    static bool s_open;
    static int s_selectedSquadId;
    static ulong s_editingLastingId;
    static string s_prefix = "";
    static string s_suffix = "";
    static string s_replace = "";
    static TitlePlaces s_places = TitlePlaces.All;
    static readonly HashSet<ulong> s_alsoApply = [];
    static int s_squadPage;
    static int s_memberPage;
    static int s_alsoPage;
    static string s_status = "";

    long _lastRefreshedRevision = -1;
    long _embeddedStamp;
    long _overlayStamp;
    Action? _refreshText;

    public static bool IsOpen => s_open;

    public static void Toggle()
    {
        if (s_open) Close();
        else Open();
    }

    /// <summary>
    /// Opens the editor focused directly on the character with <paramref name="lastingId"/> (across active and town squads).
    /// Returns false if that character is not present in the current view.
    /// </summary>
    public static bool OpenForCharacter(ulong lastingId)
    {
        if (lastingId == 0) return false;
        var view = TitlesSystem.View;
        foreach (var sq in view.Squads)
        {
            foreach (var m in sq.Members)
            {
                if (m.LastingId == lastingId)
                {
                    Open(sq.SquadId, lastingId);
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// Opens the editor focused directly on the character with <paramref name="characterId"/> (across active and town squads).
    /// </summary>
    public static bool OpenForCharacter(CharacterId characterId)
    {
        if (characterId.IsNone) return false;
        var view = TitlesSystem.View;
        foreach (var sq in view.Squads)
        {
            foreach (var m in sq.Members)
            {
                if (m.CharacterId == characterId)
                {
                    Open(sq.SquadId, m.LastingId);
                    return true;
                }
            }
        }
        return false;
    }

    public static void Open(int? preferSquadId = null, ulong? preferLastingId = null)
    {
        var view = TitlesSystem.View;
        if (preferSquadId is { } sid && view.Squads.Any(s => s.SquadId == sid))
            s_selectedSquadId = sid;
        else if (!view.Squads.Any(s => s.SquadId == s_selectedSquadId))
            s_selectedSquadId = view.Squads.FirstOrDefault(s => s.SquadId == view.ActiveSquadId)?.SquadId
                ?? view.Squads.FirstOrDefault()?.SquadId ?? 0;

        var squad = view.Squads.FirstOrDefault(s => s.SquadId == s_selectedSquadId);
        MemberView? pick = null;
        if (preferLastingId is { } lid)
            pick = squad?.Members.FirstOrDefault(m => m.LastingId == lid);
        pick ??= squad?.Members.FirstOrDefault(m => m.LastingId == s_editingLastingId)
            ?? squad?.Members.FirstOrDefault();

        if (pick is not null)
            LoadMemberIntoEditor(pick.LastingId, view);
        else
            ClearEditorFields();

        s_status = "";
        s_open = true;
    }

    public static void Close() => s_open = false;

    static void LoadMemberIntoEditor(ulong lastingId, TitlesSnapshot view)
    {
        s_editingLastingId = lastingId;
        s_alsoApply.Clear();
        s_alsoPage = 0;
        if (view.Rules.TryGetValue(lastingId, out var rule))
        {
            s_prefix = rule.Prefix;
            s_suffix = rule.Suffix;
            s_replace = rule.Replace;
            s_places = rule.Places;
        }
        else
        {
            s_prefix = "";
            s_suffix = "";
            s_replace = "";
            s_places = TitlePlaces.All;
        }
    }

    static void ClearEditorFields()
    {
        s_editingLastingId = 0;
        s_prefix = "";
        s_suffix = "";
        s_replace = "";
        s_places = TitlePlaces.All;
        s_alsoApply.Clear();
        s_alsoPage = 0;
    }

    public void Register(UiRegistration registration)
    {
        _refreshText = registration.RefreshText;
        registration.AddText(FormatShownText);

        var btn = new UiStyle
        {
            Skin = "Kenshi_Button1Skin",
            Text = Ink,
            TextAlign = "Center",
            FontName = "Kenshi_StandardFont_Medium",
            TextScale = 0.85f,
        };
        var checkBtn = new UiStyle
        {
            Skin = "Kenshi_Button1Skin",
            Text = Ink,
            TextAlign = "Left VCenter",
            FontName = "Kenshi_StandardFont_Medium",
            TextScale = 0.80f,
            TextPadding = new(7, 0, 4, 0),
        };
        var rowBtn = new UiStyle
        {
            Background = new(0.11f, 0.10f, 0.08f, 0.90f),
            Text = Ink,
            TextAlign = "Left VCenter",
            FontName = "Kenshi_StandardFont_Medium",
            TextScale = 0.84f,
            TextPadding = new(8, 0, 6, 0),
        };

        var keys = new Keys(
            Panel: registration.RegisterStyle("panel", new UiStyle { Skin = "Kenshi_FloatingPanelSkin", Background = new(0.10f, 0.09f, 0.08f, 0.97f), Text = Ink }),
            Card: registration.RegisterStyle("card", new UiStyle { Background = new(0.08f, 0.07f, 0.06f, 0.92f), Text = Ink }),
            HeaderBar: registration.RegisterStyle("header", new UiStyle { Background = new(0.14f, 0.12f, 0.10f, 0.96f), Text = Ink }),
            PreviewCard: registration.RegisterStyle("preview-card", new UiStyle { Background = new(0.13f, 0.11f, 0.08f, 0.95f), Text = Lit }),
            TitleLeft: registration.RegisterStyle("title-left", new UiStyle { Text = Bright, TextAlign = "Left VCenter", FontName = "Kenshi_StandardFont_Medium", TextScale = 1.02f }),
            Text: registration.RegisterStyle("text", new UiStyle { Text = Ink, TextAlign = "Left VCenter", TextScale = 0.84f }),
            TextBright: registration.RegisterStyle("text-bright", new UiStyle { Text = Bright, TextAlign = "Left VCenter", FontName = "Kenshi_StandardFont_Medium", TextScale = 0.88f }),
            TextGold: registration.RegisterStyle("text-gold", new UiStyle { Text = Lit, TextAlign = "Left VCenter", FontName = "Kenshi_StandardFont_Medium", TextScale = 0.92f }),
            Note: registration.RegisterStyle("note", new UiStyle { Text = Dim, TextAlign = "Left VCenter", TextScale = 0.78f }),
            NoteRight: registration.RegisterStyle("note-right", new UiStyle { Text = Dim, TextAlign = "Right VCenter", TextScale = 0.78f }),
            StatusText: registration.RegisterStyle("status-text", new UiStyle { Text = Good, TextAlign = "Left VCenter", TextScale = 0.82f }),
            Input: registration.RegisterStyle("input", new UiStyle { Skin = "Kenshi_EditBox", Background = new(0.04f, 0.035f, 0.03f, 0.96f), Text = Bright, TextAlign = "Left VCenter", FontName = "Kenshi_StandardFont_Medium", TextScale = 0.86f, TextPadding = new(8, 0, 8, 0) }),
            Button: registration.RegisterStyle("button", btn),
            ButtonChosen: registration.RegisterStyle("button-chosen", btn with { Text = Lit }),
            CheckOn: registration.RegisterStyle("check-on", checkBtn with { Text = Lit }),
            CheckOff: registration.RegisterStyle("check-off", checkBtn with { Text = Dim }),
            RowNormal: registration.RegisterStyle("row-normal", rowBtn),
            RowSelected: registration.RegisterStyle("row-selected", rowBtn with { Background = new(0.21f, 0.17f, 0.11f, 0.96f), Text = Lit }),
            SquadTabButton: registration.RegisterStyle("squad-tab-btn", new UiStyle { Skin = "Kenshi_Button1Skin", Text = Bright, TextAlign = "Center", FontName = "Kenshi_StandardFont_Medium", TextScale = 0.85f }),
            Backdrop: registration.RegisterStyle("backdrop", new UiStyle()),
            Do: registration.RegisterAction("do", c => HandleAction(c.Argument)),
            TextDo: registration.RegisterAction("text", c => HandleText(c.Argument, c.Text)),
            Node: registration.Key);

        registration.AddScreenControls("overview", "NewSquadButton", UiAnchorPlacement.Left, ctx => BuildSquadsTabButton(ctx, keys));
        registration.AddScreenControls("overview", "SquadsPanel", UiAnchorPlacement.Inside, ctx => BuildEmbeddedEditor(ctx, keys));
        registration.Contribute(UiSlots.Overlay, frame => BuildWindow(frame, keys), order: 1015);
    }

    static volatile Func<ulong, ShownPlace, bool>? s_fiefdomHasTitleAt;
    static int s_fiefdomCheckedAsmCount = -1;
    static bool s_fiefdomFound;

    static bool HasFiefdomJobTitleAt(ulong lastingId, ShownPlace place)
    {
        if (lastingId == 0) return false;
        if (!Volatile.Read(ref s_fiefdomFound))
        {
            var asms = AppDomain.CurrentDomain.GetAssemblies();
            if (asms.Length != Volatile.Read(ref s_fiefdomCheckedAsmCount))
            {
                foreach (var asm in asms)
                {
                    var sysType = asm.GetType("Fiefdom.FiefdomSystem");
                    if (sysType is null) continue;
                    var m = sysType.GetMethod("HasActiveJobTitleAt",
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static,
                        [typeof(ulong), typeof(ShownPlace)]);
                    if (m is not null)
                        s_fiefdomHasTitleAt = m.CreateDelegate<Func<ulong, ShownPlace, bool>>();
                    Volatile.Write(ref s_fiefdomFound, true);
                    break;
                }
                Volatile.Write(ref s_fiefdomCheckedAsmCount, asms.Length);
            }
        }
        return s_fiefdomHasTitleAt is { } check && check(lastingId, place);
    }

    static readonly Func<ShownTextContext, string?> s_getShownOriginal = BuildShownOriginalGetter();

    static Func<ShownTextContext, string?> BuildShownOriginalGetter()
    {
        var prop = typeof(ShownTextContext).GetProperty("Original", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
        if (prop?.PropertyType == typeof(string) && prop.GetMethod is { } getter)
        {
            try
            {
                var p = System.Linq.Expressions.Expression.Parameter(typeof(ShownTextContext), "ctx");
                return System.Linq.Expressions.Expression.Lambda<Func<ShownTextContext, string?>>(
                    System.Linq.Expressions.Expression.Property(p, getter), p).Compile();
            }
            catch { }
        }
        return static _ => null;
    }

    static string? FormatShownText(ShownTextContext ctx)
    {
        if (ctx.Character == 0) return null;
        if (ctx.Kind != ShownTextKind.Name && ctx.Kind != ShownTextKind.Record) return null;
        if (ctx.Kind == ShownTextKind.Name && ctx.Field != "character") return null;

        var rules = TitlesSystem.View.Rules;
        if (rules.Count == 0 || !rules.TryGetValue(ctx.Character, out var rule)) return null;
        if (!rule.IgnoresExternalTitles && HasFiefdomJobTitleAt(ctx.Character, ctx.Place)) return null;
        string? orig = rule.IgnoresExternalTitles ? s_getShownOriginal(ctx) : null;
        string baseText = !string.IsNullOrEmpty(orig) ? orig : ctx.Text;
        return rule.FormatAt(baseText, ctx.Place);
    }

    static UiNode BuildSquadsTabButton(UiScreenContext ctx, Keys keys)
    {
        float w = Math.Max(110f, ctx.Anchor.Width - 6f);
        float h = Math.Max(22f, ctx.Anchor.Height);
        return new UiNode(keys.Node("open-titles-btn"), UiNodeKind.Button)
        {
            Placement = new UiPlacement(w, h, 0f, 0f),
            Style = s_open ? keys.ButtonChosen : keys.SquadTabButton,
            Text = s_open ? "BACK TO SQUADS" : "CHARACTER TITLES",
            Tooltip = "Set display-only prefixes, suffixes, or replacement titles for your characters",
            Action = keys.Do,
            Argument = "toggle",
        };
    }

    UiNode? BuildEmbeddedEditor(UiScreenContext ctx, Keys keys)
    {
        RefreshTextIfNeeded();
        if (!s_open) return null;

        _embeddedStamp = _overlayStamp + 1;
        var view = TitlesSystem.View;
        EnsureValidSelection(view);

        float w = Math.Max(560f, ctx.Anchor.Width);
        float h = Math.Max(420f, ctx.Anchor.Height);
        return BuildEditorPanel(w, h, 0f, 0f, keys, view, embedded: true);
    }

    void RefreshTextIfNeeded()
    {
        var view = TitlesSystem.View;
        if (view.Revision != _lastRefreshedRevision)
        {
            _lastRefreshedRevision = view.Revision;
            _refreshText?.Invoke();
        }
    }

    UiNode BuildWindow(UiFrameContext frame, Keys keys)
    {
        _overlayStamp++;
        RefreshTextIfNeeded();

        // When Faithful UI's SquadsPanel is actively drawing the embedded editor, do not draw a duplicate overlay popup.
        // In MeitouUI (which has no SquadsPanel anchor), the floating overlay popup renders even when Overview is open.
        if (!s_open || _embeddedStamp >= _overlayStamp)
            return new UiNode(keys.Node("root")) { Visible = false };

        var view = TitlesSystem.View;
        EnsureValidSelection(view);

        float scale = Math.Clamp(Math.Min(frame.Viewport.Width / 1280f, frame.Viewport.Height / 720f), 0.85f, 1.35f);
        float winW = 790f * scale;
        float winH = 554f * scale;
        float left = Math.Max(8f, (frame.Viewport.Width - winW) * 0.5f);
        float top = Math.Max(8f, (frame.Viewport.Height - winH) * 0.5f);

        var root = new UiNode(keys.Node("root"))
        {
            Placement = new UiPlacement(frame.Viewport.Width, frame.Viewport.Height, 0f, 0f),
            Layer = UiOverlayLayer.Popup,
        };

        root.Children.Add(new UiNode(keys.Node("backdrop"), UiNodeKind.Button)
        {
            Placement = new UiPlacement(frame.Viewport.Width, frame.Viewport.Height, 0f, 0f),
            Style = keys.Backdrop,
            Action = keys.Do,
            Argument = "close",
        });

        root.Children.Add(BuildEditorPanel(winW, winH, left, top, keys, view, embedded: false));
        return root;
    }

    static UiNode BuildEditorPanel(float pixelW, float pixelH, float left, float top, Keys keys, TitlesSnapshot view, bool embedded)
    {
        float scale = Math.Clamp(Math.Min(pixelW / 790f, pixelH / 528f), 0.80f, 1.35f);
        float winW = pixelW / scale;
        float winH = pixelH / scale;
        float Px(float n) => n * scale;
        UiPlacement P(float w, float h, float l = 0f, float t = 0f) => new(Px(w), Px(h), Px(l), Px(t));

        var win = new UiNode(keys.Node(embedded ? "embedded-window" : "window"))
        {
            Placement = new UiPlacement(pixelW, pixelH, left, top),
            Style = keys.Panel,
        };

        // Header bar
        var header = new UiNode(keys.Node("header")) { Placement = P(winW - 16f, 32f, 8f, 8f), Style = keys.HeaderBar };
        header.Children.Add(new UiNode(keys.Node("title"), UiNodeKind.Label)
        {
            Placement = P(winW - 90f, 32f, 10f, 0f),
            Style = keys.TitleLeft,
            Text = "UNINTRUSIVE CHARACTER TITLES",
        });
        header.Children.Add(new UiNode(keys.Node("close-x"), UiNodeKind.Button)
        {
            Placement = P(28f, 24f, winW - 48f, 4f),
            Style = keys.Button,
            Text = "X",
            Action = keys.Do,
            Argument = "close",
        });
        win.Children.Add(header);

        // Squad switcher row (paged if squads exceed available width)
        float sqRowY = 46f;
        float stripW = winW - 16f;
        var sqStrip = new UiNode(keys.Node("squad-strip")) { Placement = P(stripW, 26f, 8f, sqRowY) };
        var sqPages = PaginateSquads(view.Squads, stripW - 60f);
        if (sqPages.Count > 0)
        {
            s_squadPage = Math.Clamp(s_squadPage, 0, sqPages.Count - 1);
            float sx = 0f;
            foreach (var (sq, bw) in sqPages[s_squadPage])
            {
                string label = $"{sq.Name} ({sq.Members.Count})";
                bool active = sq.SquadId == s_selectedSquadId;
                sqStrip.Children.Add(new UiNode(keys.Node($"sq-{sq.SquadId}"), UiNodeKind.Button)
                {
                    Placement = P(bw, 24f, sx, 1f),
                    Style = active ? keys.ButtonChosen : keys.Button,
                    Text = label,
                    Action = keys.Do,
                    Argument = "squad:" + sq.SquadId.ToString(CultureInfo.InvariantCulture),
                });
                sx += bw + 4f;
            }
            if (sqPages.Count > 1)
            {
                sqStrip.Children.Add(new UiNode(keys.Node("sq-prev"), UiNodeKind.Button)
                {
                    Placement = P(24f, 24f, stripW - 52f, 1f),
                    Style = keys.Button,
                    Text = "<",
                    Enabled = s_squadPage > 0,
                    Action = keys.Do,
                    Argument = "sq-page:prev",
                });
                sqStrip.Children.Add(new UiNode(keys.Node("sq-next"), UiNodeKind.Button)
                {
                    Placement = P(24f, 24f, stripW - 24f, 1f),
                    Style = keys.Button,
                    Text = ">",
                    Enabled = s_squadPage + 1 < sqPages.Count,
                    Action = keys.Do,
                    Argument = "sq-page:next",
                });
            }
        }
        win.Children.Add(sqStrip);

        var activeSquad = view.Squads.FirstOrDefault(s => s.SquadId == s_selectedSquadId);
        var editingMember = activeSquad?.Members.FirstOrDefault(m => m.LastingId == s_editingLastingId);

        const float bodyY = 78f;
        float bodyH = Math.Max(340f, winH - bodyY - 46f);
        float leftW = Math.Clamp(winW * 0.27f, 180f, 230f);
        float rightX = 8f + leftW + 8f;
        float rightW = winW - rightX - 8f;

        // Left column: Squad member list (paged so every character is reachable without relying on wheel scroll)
        var leftCard = new UiNode(keys.Node("members-card")) { Placement = P(leftW, bodyH, 8f, bodyY), Style = keys.Card };
        int totalMembers = activeSquad?.Members.Count ?? 0;
        int membersPerPage = Math.Max(1, (int)((bodyH - 34f) / 28f));
        int memberPages = Math.Max(1, (totalMembers + membersPerPage - 1) / membersPerPage);
        s_memberPage = Math.Clamp(s_memberPage, 0, memberPages - 1);

        leftCard.Children.Add(new UiNode(keys.Node("members-head"), UiNodeKind.Label)
        {
            Placement = P(memberPages > 1 ? leftW - 88f : leftW - 12f, 22f, 8f, 4f),
            Style = keys.Note,
            Text = memberPages > 1 ? TitlesMod.Tr("MEMBERS ({1}/{2})", s_memberPage + 1, memberPages) : "SQUAD MEMBERS (* = titled)",
        });
        if (memberPages > 1)
        {
            leftCard.Children.Add(new UiNode(keys.Node("mem-prev"), UiNodeKind.Button)
            {
                Placement = P(34f, 20f, leftW - 76f, 5f),
                Style = keys.Button,
                Text = "Up",
                Enabled = s_memberPage > 0,
                Action = keys.Do,
                Argument = "mem-page:prev",
            });
            leftCard.Children.Add(new UiNode(keys.Node("mem-next"), UiNodeKind.Button)
            {
                Placement = P(38f, 20f, leftW - 40f, 5f),
                Style = keys.Button,
                Text = "Dn",
                Enabled = s_memberPage + 1 < memberPages,
                Action = keys.Do,
                Argument = "mem-page:next",
            });
        }

        if (activeSquad is null || totalMembers == 0)
        {
            leftCard.Children.Add(new UiNode(keys.Node("no-members"), UiNodeKind.Label)
            {
                Placement = P(leftW - 16f, 24f, 8f, 30f),
                Style = keys.Note,
                Text = "No characters in this squad.",
            });
        }
        else
        {
            int start = s_memberPage * membersPerPage;
            int end = Math.Min(totalMembers, start + membersPerPage);
            for (int i = start; i < end; i++)
            {
                var m = activeSquad.Members[i];
                bool isSel = m.LastingId == s_editingLastingId;
                bool hasRule = view.Rules.TryGetValue(m.LastingId, out var mRule);
                string caption = hasRule ? $"* {m.RegularName}" : m.RegularName;
                float ry = 28f + (i - start) * 28f;
                leftCard.Children.Add(new UiNode(keys.Node($"mem-{m.LastingId}"), UiNodeKind.Button)
                {
                    Placement = P(leftW - 12f, 26f, 6f, ry),
                    Style = isSel ? keys.RowSelected : keys.RowNormal,
                    Text = caption,
                    Tooltip = hasRule ? TitlesMod.Tr("Current title: {1}", mRule!.Format(m.RegularName)) : "",
                    Action = keys.Do,
                    Argument = "member:" + m.LastingId.ToString(CultureInfo.InvariantCulture),
                });
            }
        }
        win.Children.Add(leftCard);

        // Right column: Editor
        var rightCard = new UiNode(keys.Node("editor-card")) { Placement = P(rightW, bodyH, rightX, bodyY), Style = keys.Card };
        win.Children.Add(rightCard);

        if (editingMember is null)
        {
            rightCard.Children.Add(new UiNode(keys.Node("no-pick"), UiNodeKind.Label)
            {
                Placement = P(rightW - 24f, 30f, 12f, 16f),
                Style = keys.Note,
                Text = "Select a player character on the left to edit their title.",
            });
        }
        else
        {
            BuildEditorContent(rightCard, rightW, bodyH, scale, keys, view, editingMember, activeSquad!);
        }

        // Footer bar
        float footerY = bodyY + bodyH + 6f;
        int targetCount = editingMember is null ? 0 : 1 + CountValidAlsoApply(activeSquad);

        win.Children.Add(new UiNode(keys.Node("status-lbl"), UiNodeKind.Label)
        {
            Placement = P(winW - 340f, 30f, 12f, footerY + 2f),
            Style = keys.StatusText,
            Text = s_status,
        });

        string clearLabel = targetCount <= 1 ? "Clear title" : TitlesMod.Plural("Clear {1} title", "Clear {1} titles", targetCount, targetCount);
        win.Children.Add(new UiNode(keys.Node("clear-btn"), UiNodeKind.Button)
        {
            Placement = P(130f, 30f, winW - 318f, footerY + 2f),
            Style = keys.Button,
            Text = clearLabel,
            Enabled = targetCount > 0,
            Action = keys.Do,
            Argument = "clear",
        });

        string applyLabel = targetCount <= 1 ? "Apply to 1 character" : TitlesMod.Plural("Apply to {1} character", "Apply to {1} characters", targetCount, targetCount);
        win.Children.Add(new UiNode(keys.Node("apply-btn"), UiNodeKind.Button)
        {
            Placement = P(174f, 30f, winW - 182f, footerY + 2f),
            Style = keys.ButtonChosen,
            Text = applyLabel,
            Enabled = targetCount > 0,
            Action = keys.Do,
            Argument = "apply",
        });

        return win;
    }

    static void BuildEditorContent(UiNode card, float cardW, float cardH, float scale, Keys keys, TitlesSnapshot view, MemberView member, SquadRosterView squad)
    {
        float Px(float n) => n * scale;
        UiPlacement P(float w, float h, float l = 0f, float t = 0f) => new(Px(w), Px(h), Px(l), Px(t));

        float pad = 10f;
        float innerW = cardW - pad * 2f;
        float y = 8f;

        // Top info line
        card.Children.Add(new UiNode(keys.Node("editing-lbl"), UiNodeKind.Label)
        {
            Placement = P(innerW * 0.58f, 22f, pad, y),
            Style = keys.TextBright,
            Text = TitlesMod.Tr("Editing: {1}", member.RegularName),
        });
        card.Children.Add(new UiNode(keys.Node("editing-hint"), UiNodeKind.Label)
        {
            Placement = P(innerW * 0.42f, 22f, pad + innerW * 0.58f, y),
            Style = keys.NoteRight,
            Text = "Display only; exact spacing kept",
        });
        y += 26f;

        // Prefix, Suffix, Replace text boxes
        const float lblW = 112f;
        float boxW = innerW - lblW - 4f;

        AddInputRow(card, keys, scale, "prefix", "Prefix:", s_prefix, pad, y, lblW, boxW);
        y += 28f;
        AddInputRow(card, keys, scale, "suffix", "Suffix:", s_suffix, pad, y, lblW, boxW);
        y += 28f;
        AddInputRow(card, keys, scale, "replace", "Replace ({$n}):", s_replace, pad, y, lblW, boxW);
        y += 30f;

        // Live preview
        var draftRule = TitleRule.Clean(s_prefix, s_suffix, s_replace, s_places);
        string preview = draftRule.IsEmpty ? member.RegularName : draftRule.Format(member.RegularName);
        string modeTag = draftRule.IsEmpty
            ? "Regular name"
            : draftRule.Replace.Length > 0 ? "Replace template" : "Prefix + Suffix";

        var prevBox = new UiNode(keys.Node("preview-box")) { Placement = P(innerW, 30f, pad, y), Style = keys.PreviewCard };
        prevBox.Children.Add(new UiNode(keys.Node("preview-lbl"), UiNodeKind.Label)
        {
            Placement = P(innerW - 120f, 30f, 8f, 0f),
            Style = keys.TextGold,
            Text = TitlesMod.Tr("Preview: {1}", preview),
        });
        prevBox.Children.Add(new UiNode(keys.Node("preview-mode"), UiNodeKind.Label)
        {
            Placement = P(110f, 30f, innerW - 116f, 0f),
            Style = keys.NoteRight,
            Text = modeTag,
        });
        card.Children.Add(prevBox);
        y += 36f;

        // Checkboxes for the seven places outside dialogue (2 columns x 4 rows)
        card.Children.Add(new UiNode(keys.Node("places-lbl"), UiNodeKind.Label)
        {
            Placement = P(innerW - 120f, 20f, pad, y),
            Style = keys.Note,
            Text = "Show formatted name in:",
        });
        card.Children.Add(new UiNode(keys.Node("places-all"), UiNodeKind.Button)
        {
            Placement = P(52f, 20f, pad + innerW - 110f, y),
            Style = keys.Button,
            Text = "All",
            Action = keys.Do,
            Argument = "places:all",
        });
        card.Children.Add(new UiNode(keys.Node("places-none"), UiNodeKind.Button)
        {
            Placement = P(54f, 20f, pad + innerW - 54f, y),
            Style = keys.Button,
            Text = "None",
            Action = keys.Do,
            Argument = "places:none",
        });
        y += 23f;

        float colW = (innerW - 6f) * 0.5f;
        for (int i = 0; i < TitleRule.AllPlaces.Length; i++)
        {
            var (flag, label, desc) = TitleRule.AllPlaces[i];
            int col = i / 4;
            int row = i % 4;
            bool on = (s_places & flag) != 0;
            card.Children.Add(new UiNode(keys.Node($"place-{(int)flag}"), UiNodeKind.Button)
            {
                Placement = P(colW, 22f, pad + col * (colW + 6f), y + row * 24f),
                Style = on ? keys.CheckOn : keys.CheckOff,
                Text = (on ? "[X] " : "[ ] ") + TitlesMod.Tr(label),
                Tooltip = TitlesMod.Tr(desc),
                Action = keys.Do,
                Argument = "place:" + ((int)flag).ToString(CultureInfo.InvariantCulture),
            });
        }
        y += 98f;

        // How the title is spoken in dialogue, with the result beside the choices
        const float dlgLblW = 92f;
        var dlgMode = draftRule.DialogueMode;
        card.Children.Add(new UiNode(keys.Node("dialogue-lbl"), UiNodeKind.Label)
        {
            Placement = P(dlgLblW, 22f, pad, y),
            Style = keys.Note,
            Text = TitlesMod.Tr("In dialogue:"),
        });
        float dx = pad + dlgLblW;
        foreach (var (mode, label, desc) in TitleRule.AllDialogueModes)
        {
            float bw = mode == TitleDialogueMode.Full ? 72f : 118f;
            card.Children.Add(new UiNode(keys.Node($"dialogue-{(int)mode}"), UiNodeKind.Button)
            {
                Placement = P(bw, 22f, dx, y),
                Style = mode == dlgMode ? keys.ButtonChosen : keys.Button,
                Text = TitlesMod.Tr(label),
                Tooltip = TitlesMod.Tr(desc),
                Action = keys.Do,
                Argument = "dialogue:" + ((int)mode).ToString(CultureInfo.InvariantCulture),
            });
            dx += bw + 4f;
        }
        card.Children.Add(new UiNode(keys.Node("dialogue-preview"), UiNodeKind.Label)
        {
            Placement = P(pad + innerW - dx - 4f, 22f, dx + 4f, y),
            Style = keys.TextGold,
            Text = draftRule.FormatDialogue(member.RegularName),
        });
        y += 26f;

        // Per-character option to suppress external town job titles (e.g. Fiefdom)
        bool ignoreExt = (s_places & TitlePlaces.IgnoreExternalTitles) != 0;
        card.Children.Add(new UiNode(keys.Node("ignore-external"), UiNodeKind.Button)
        {
            Placement = P(innerW, 22f, pad, y),
            Style = ignoreExt ? keys.CheckOn : keys.CheckOff,
            Text = (ignoreExt ? "[X] " : "[ ] ") + TitlesMod.Tr("Ignore town job titles (this character only)"),
            Tooltip = "When checked, Fiefdom job titles are hidden on this character so only this title shows",
            Action = keys.Do,
            Argument = "ignore-external:toggle",
        });
        y += 26f;

        // "Also apply to:" squadmate checkboxes (paged 2-column grid so every squadmate is reachable)
        var others = squad.Members.Where(m => m.LastingId != member.LastingId).ToList();
        float alsoH = Math.Max(48f, cardH - (y + 23f) - 6f);
        int alsoRowsPerPage = Math.Max(1, (int)(alsoH / 24f));
        int alsoPerPage = alsoRowsPerPage * 2;
        int alsoPages = Math.Max(1, (others.Count + alsoPerPage - 1) / alsoPerPage);
        s_alsoPage = Math.Clamp(s_alsoPage, 0, alsoPages - 1);

        int tickedCount = CountValidAlsoApply(squad);
        string alsoHeader = alsoPages > 1
            ? TitlesMod.Tr("Also apply to ({1}/{2}, page {3}/{4}):", tickedCount, others.Count, s_alsoPage + 1, alsoPages)
            : tickedCount > 0 ? TitlesMod.Tr("Also apply to ({1}, {2} selected):", squad.Name, tickedCount) : TitlesMod.Tr("Also apply to ({1}):", squad.Name);

        float alsoBtnReserve = alsoPages > 1 ? 188f : 116f;
        card.Children.Add(new UiNode(keys.Node("also-lbl"), UiNodeKind.Label)
        {
            Placement = P(innerW - alsoBtnReserve - 4f, 20f, pad, y),
            Style = keys.Note,
            Text = alsoHeader,
        });
        if (alsoPages > 1)
        {
            card.Children.Add(new UiNode(keys.Node("also-prev"), UiNodeKind.Button)
            {
                Placement = P(32f, 20f, pad + innerW - 188f, y),
                Style = keys.Button,
                Text = "Up",
                Enabled = s_alsoPage > 0,
                Action = keys.Do,
                Argument = "also-page:prev",
            });
            card.Children.Add(new UiNode(keys.Node("also-next"), UiNodeKind.Button)
            {
                Placement = P(34f, 20f, pad + innerW - 152f, y),
                Style = keys.Button,
                Text = "Dn",
                Enabled = s_alsoPage + 1 < alsoPages,
                Action = keys.Do,
                Argument = "also-page:next",
            });
        }
        card.Children.Add(new UiNode(keys.Node("also-all"), UiNodeKind.Button)
        {
            Placement = P(54f, 20f, pad + innerW - 112f, y),
            Style = keys.Button,
            Text = "All",
            Enabled = others.Count > 0,
            Action = keys.Do,
            Argument = "also:all",
        });
        card.Children.Add(new UiNode(keys.Node("also-none"), UiNodeKind.Button)
        {
            Placement = P(54f, 20f, pad + innerW - 54f, y),
            Style = keys.Button,
            Text = "None",
            Enabled = others.Count > 0,
            Action = keys.Do,
            Argument = "also:none",
        });
        y += 23f;

        if (others.Count == 0)
        {
            card.Children.Add(new UiNode(keys.Node("also-empty"), UiNodeKind.Label)
            {
                Placement = P(innerW - 8f, 22f, pad + 4f, y),
                Style = keys.Note,
                Text = "No other members in this squad.",
            });
        }
        else
        {
            float mateColW = (innerW - 6f) * 0.5f;
            int start = s_alsoPage * alsoPerPage;
            int end = Math.Min(others.Count, start + alsoPerPage);
            for (int i = start; i < end; i++)
            {
                int rel = i - start;
                int row = rel / 2;
                int col = rel % 2;
                var mate = others[i];
                bool ticked = s_alsoApply.Contains(mate.LastingId);
                bool hasRule = view.Rules.TryGetValue(mate.LastingId, out var mateRule);
                string mark = hasRule ? "* " : "";
                card.Children.Add(new UiNode(keys.Node($"also-{mate.LastingId}"), UiNodeKind.Button)
                {
                    Placement = P(mateColW, 22f, pad + col * (mateColW + 6f), y + row * 24f),
                    Style = ticked ? keys.CheckOn : keys.CheckOff,
                    Text = ticked ? $"[X] {mark}{mate.RegularName}" : $"[ ] {mark}{mate.RegularName}",
                    Tooltip = hasRule ? TitlesMod.Tr("Current title: {1}", mateRule!.Format(mate.RegularName)) : "",
                    Action = keys.Do,
                    Argument = "also-toggle:" + mate.LastingId.ToString(CultureInfo.InvariantCulture),
                });
            }
        }
    }

    static List<List<(SquadRosterView Squad, float Width)>> PaginateSquads(IReadOnlyList<SquadRosterView> squads, float maxRowW)
    {
        var pages = new List<List<(SquadRosterView, float)>>();
        var current = new List<(SquadRosterView, float)>();
        float x = 0f;
        foreach (var sq in squads)
        {
            string label = $"{sq.Name} ({sq.Members.Count})";
            float bw = Math.Clamp(label.Length * 7.5f + 18f, 88f, 180f);
            if (current.Count > 0 && x + bw > maxRowW)
            {
                pages.Add(current);
                current = [];
                x = 0f;
            }
            current.Add((sq, bw));
            x += bw + 4f;
        }
        if (current.Count > 0) pages.Add(current);
        return pages;
    }

    static void AddInputRow(UiNode card, Keys keys, float scale, string name, string label, string value, float x, float y, float lblW, float boxW)
    {
        float Px(float n) => n * scale;
        card.Children.Add(new UiNode(keys.Node($"{name}-lbl"), UiNodeKind.Label)
        {
            Placement = new UiPlacement(Px(lblW), Px(24f), Px(x), Px(y)),
            Style = keys.Text,
            Text = label,
        });
        var frame = new UiNode(keys.Node($"{name}-frame"))
        {
            Placement = new UiPlacement(Px(boxW), Px(24f), Px(x + lblW + 4f), Px(y)),
            Style = keys.HeaderBar,
        };
        frame.Children.Add(new UiNode(keys.Node($"{name}-box"), UiNodeKind.TextBox)
        {
            Placement = new UiPlacement(Px(boxW - 2f), Px(22f), Px(1f), Px(1f)),
            Style = keys.Input,
            Text = value,
            Action = keys.TextDo,
            Argument = name,
            MaxLength = TitleRule.MaxFieldLength,
        });
        card.Children.Add(frame);
    }

    static void EnsureValidSelection(TitlesSnapshot view)
    {
        if (view.Squads.Count == 0)
        {
            s_selectedSquadId = 0;
            s_editingLastingId = 0;
            return;
        }
        var sq = view.Squads.FirstOrDefault(s => s.SquadId == s_selectedSquadId);
        if (sq is null)
        {
            sq = view.Squads.FirstOrDefault(s => s.SquadId == view.ActiveSquadId) ?? view.Squads[0];
            s_selectedSquadId = sq.SquadId;
        }
        if (sq.Members.Count > 0 && !sq.Members.Any(m => m.LastingId == s_editingLastingId))
            LoadMemberIntoEditor(sq.Members[0].LastingId, view);
    }

    static int CountValidAlsoApply(SquadRosterView? squad)
    {
        if (squad is null || s_alsoApply.Count == 0) return 0;
        int n = 0;
        foreach (var m in squad.Members)
        {
            if (m.LastingId != s_editingLastingId && s_alsoApply.Contains(m.LastingId))
                n++;
        }
        return n;
    }

    void HandleText(string argument, string text)
    {
        switch (argument)
        {
            case "prefix": s_prefix = text; break;
            case "suffix": s_suffix = text; break;
            case "replace": s_replace = text; break;
        }
        s_status = "";
    }

    void HandleAction(string argument)
    {
        var view = TitlesSystem.View;
        if (argument == "toggle")
        {
            if (s_open) Close();
            else Open();
            return;
        }
        if (argument == "open")
        {
            Open();
            return;
        }
        if (argument == "close")
        {
            Close();
            return;
        }
        if (argument.StartsWith("squad:", StringComparison.Ordinal)
            && int.TryParse(argument.AsSpan(6), NumberStyles.Integer, CultureInfo.InvariantCulture, out int sqId))
        {
            s_selectedSquadId = sqId;
            s_memberPage = 0;
            s_alsoPage = 0;
            var sq = view.Squads.FirstOrDefault(s => s.SquadId == sqId);
            if (sq is { Members.Count: > 0 })
                LoadMemberIntoEditor(sq.Members[0].LastingId, view);
            else
                ClearEditorFields();
            s_status = "";
            return;
        }
        if (argument == "sq-page:prev") { s_squadPage = Math.Max(0, s_squadPage - 1); return; }
        if (argument == "sq-page:next") { s_squadPage++; return; }
        if (argument == "mem-page:prev") { s_memberPage = Math.Max(0, s_memberPage - 1); return; }
        if (argument == "mem-page:next") { s_memberPage++; return; }
        if (argument == "also-page:prev") { s_alsoPage = Math.Max(0, s_alsoPage - 1); return; }
        if (argument == "also-page:next") { s_alsoPage++; return; }
        if (argument.StartsWith("member:", StringComparison.Ordinal)
            && ulong.TryParse(argument.AsSpan(7), NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong lid))
        {
            LoadMemberIntoEditor(lid, view);
            s_status = "";
            return;
        }
        if (argument == "places:all")
        {
            s_places |= TitlePlaces.NonDialogue;
            s_status = "";
            return;
        }
        if (argument == "places:none")
        {
            s_places &= ~TitlePlaces.NonDialogue;
            s_status = "";
            return;
        }
        if (argument == "ignore-external:toggle")
        {
            s_places ^= TitlePlaces.IgnoreExternalTitles;
            s_status = "";
            return;
        }
        if (argument.StartsWith("place:", StringComparison.Ordinal)
            && int.TryParse(argument.AsSpan(6), NumberStyles.Integer, CultureInfo.InvariantCulture, out int flagInt))
        {
            s_places ^= (TitlePlaces)flagInt;
            s_status = "";
            return;
        }
        if (argument.StartsWith("dialogue:", StringComparison.Ordinal)
            && int.TryParse(argument.AsSpan(9), NumberStyles.Integer, CultureInfo.InvariantCulture, out int modeInt))
        {
            s_places = TitleRule.WithDialogueMode(s_places, (TitleDialogueMode)modeInt);
            s_status = "";
            return;
        }
        if (argument == "also:all")
        {
            var sq = view.Squads.FirstOrDefault(s => s.SquadId == s_selectedSquadId);
            if (sq is not null)
            {
                s_alsoApply.Clear();
                foreach (var m in sq.Members)
                {
                    if (m.LastingId != s_editingLastingId) s_alsoApply.Add(m.LastingId);
                }
            }
            s_status = "";
            return;
        }
        if (argument == "also:none")
        {
            s_alsoApply.Clear();
            s_status = "";
            return;
        }
        if (argument.StartsWith("also-toggle:", StringComparison.Ordinal)
            && ulong.TryParse(argument.AsSpan(12), NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong mateId))
        {
            if (!s_alsoApply.Add(mateId)) s_alsoApply.Remove(mateId);
            s_status = "";
            return;
        }
        if (argument == "apply")
        {
            var targets = CollectTargets(view);
            if (targets.Count == 0) return;
            var rule = TitleRule.Clean(s_prefix, s_suffix, s_replace, s_places);
            modContext.Enqueue(new SetTitlesCommand(targets, rule) { Tick = modContext.Tick });
            s_status = !rule.HasEffect
                ? TitlesMod.Plural("Cleared title for {1} character.", "Cleared title for {1} characters.", targets.Count, targets.Count)
                : TitlesMod.Plural("Applied to {1} character.", "Applied to {1} characters.", targets.Count, targets.Count);
            return;
        }
        if (argument == "clear")
        {
            var targets = CollectTargets(view);
            if (targets.Count == 0) return;
            s_prefix = "";
            s_suffix = "";
            s_replace = "";
            s_places = TitlePlaces.All;
            modContext.Enqueue(new SetTitlesCommand(targets, null) { Tick = modContext.Tick });
            s_status = TitlesMod.Plural("Cleared title for {1} character.", "Cleared title for {1} characters.", targets.Count, targets.Count);
        }
    }

    static List<ulong> CollectTargets(TitlesSnapshot view)
    {
        var targets = new List<ulong>();
        if (s_editingLastingId != 0) targets.Add(s_editingLastingId);
        var sq = view.Squads.FirstOrDefault(s => s.SquadId == s_selectedSquadId);
        if (sq is not null)
        {
            foreach (var m in sq.Members)
            {
                if (m.LastingId != s_editingLastingId && s_alsoApply.Contains(m.LastingId))
                    targets.Add(m.LastingId);
            }
        }
        return targets;
    }
}
