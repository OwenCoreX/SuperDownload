using System;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SuperDownload.ConsoleApp.UI;

namespace SuperDownload.Tests;

[TestClass]
public sealed class HtopBarHoverTests
{
    [TestCleanup]
    public void Cleanup()
    {
        UIColors.ApplyTaskbarColor(UIColors.DefaultTaskbarColorHex);
    }

    [TestMethod]
    public void ApplyTaskbarColor_ComputesHighContrastHoverColorsForDarkAndLightThemes()
    {
        UIColors.ApplyTaskbarColor("#00AFD7");
        Assert.AreNotEqual(UIColors.TaskbarBg, UIColors.TaskbarHoverBg);
        Assert.IsTrue(UIColors.TaskbarHoverBg.R > UIColors.TaskbarBg.R);
        Assert.AreEqual(ConsoleColor.White, UIColors.TaskbarHoverFallbackBg);

        // Dark custom taskbar color should lighten on hover
        UIColors.ApplyTaskbarColor("#1E3A8A");
        Assert.IsTrue(UIColors.TaskbarHoverBg.R > UIColors.TaskbarBg.R);
        Assert.IsTrue(UIColors.TaskbarHoverBg.G > UIColors.TaskbarBg.G);
        Assert.IsTrue(UIColors.TaskbarHoverBg.B > UIColors.TaskbarBg.B);

        // Very light custom taskbar color should darken on hover so contrast stays obvious
        UIColors.ApplyTaskbarColor("#F8FAFC");
        Assert.IsTrue(UIColors.TaskbarHoverBg.R < UIColors.TaskbarBg.R);
        Assert.IsTrue(UIColors.TaskbarHoverBg.G < UIColors.TaskbarBg.G);
        Assert.IsTrue(UIColors.TaskbarHoverBg.B < UIColors.TaskbarBg.B);
    }

    [TestMethod]
    public void Layout_HighlightsOnlyHoveredEnabledItem()
    {
        UIColors.ApplyTaskbarColor(UIColors.DefaultTaskbarColorHex);

        HtopItem[] items =
        [
            new("F2", "Settings", "settings", Enabled: true),
            new("F3", "History", "history", Enabled: true),
            new("F4", "Disabled", "disabled", Enabled: false)
        ];

        IReadOnlyList<IReadOnlyList<ColoredSegment>> rows = HtopBar.Layout(
            items,
            width: 80,
            out IReadOnlyList<HtopHitbox> hitboxes,
            hoveredActionId: "history");

        Assert.AreEqual(1, rows.Count);
        Assert.AreEqual(2, hitboxes.Count);

        IReadOnlyList<ColoredSegment> segs = rows[0];
        Assert.AreEqual(6, segs.Count);

        // Item 0 ("settings") -> normal style
        Assert.AreEqual(UIColors.HtopKeyFg, segs[0].Fg);
        Assert.IsFalse(segs[0].Bold);
        Assert.AreEqual(UIColors.TaskbarBg, segs[1].Bg);
        Assert.IsFalse(segs[1].Bold);

        // Item 1 ("history") -> hovered highlight style
        Assert.AreEqual(UIColors.White, segs[2].Fg);
        Assert.IsTrue(segs[2].Bold);
        Assert.AreEqual(UIColors.TaskbarHoverBg, segs[3].Bg);
        Assert.AreEqual(UIColors.TaskbarHoverFg, segs[3].Fg);
        Assert.IsTrue(segs[3].Bold);

        // Item 2 ("disabled") -> remains muted even if hoveredActionId targets it
        IReadOnlyList<IReadOnlyList<ColoredSegment>> disabledRows = HtopBar.Layout(
            items,
            width: 80,
            out _,
            hoveredActionId: "disabled");
        Assert.AreEqual(UIColors.DarkGray, disabledRows[0][4].Fg);
        Assert.IsNull(disabledRows[0][5].Bg);
        Assert.IsFalse(disabledRows[0][5].Bold);
    }

    [TestMethod]
    public void LayoutTabs_HighlightsHoveredInactiveAndActiveTabs()
    {
        UIColors.ApplyTaskbarColor(UIColors.DefaultTaskbarColorHex);

        HtopItem[] tabs =
        [
            new("0", "All", "tab_all", Enabled: true),
            new("1", "General", "tab_general", Enabled: true)
        ];

        // Hover inactive tab
        IReadOnlyList<IReadOnlyList<ColoredSegment>> rowsHoverInactive = HtopBar.LayoutTabs(
            tabs,
            activeActionId: "tab_all",
            width: 80,
            out _,
            hoveredActionId: "tab_general");

        IReadOnlyList<ColoredSegment> segs1 = rowsHoverInactive[0];
        // segs: [0]=key0, [1]=label0, [2]=sep, [3]=key1, [4]=label1
        Assert.AreEqual(UIColors.TaskbarBg, segs1[1].Bg);
        Assert.AreEqual(UIColors.White, segs1[3].Fg);
        Assert.IsTrue(segs1[3].Bold);
        Assert.AreEqual(UIColors.White, segs1[4].Fg);
        Assert.IsTrue(segs1[4].Bold);
        Assert.IsNotNull(segs1[4].Bg);

        // Hover active tab
        IReadOnlyList<IReadOnlyList<ColoredSegment>> rowsHoverActive = HtopBar.LayoutTabs(
            tabs,
            activeActionId: "tab_all",
            width: 80,
            out _,
            hoveredActionId: "tab_all");

        Assert.AreEqual(UIColors.TaskbarHoverBg, rowsHoverActive[0][1].Bg);
        Assert.AreEqual(UIColors.TaskbarHoverFg, rowsHoverActive[0][1].Fg);
    }

    [TestMethod]
    public void HitTest_ResolvesSingleAndWrappedRowsAccurately()
    {
        HtopItem[] items =
        [
            new("F2", "Settings", "settings"),
            new("F3", "History", "history"),
            new("Ctrl+Q", "Quit", "quit")
        ];

        // Narrow width forces wrapping onto multiple rows
        IReadOnlyList<IReadOnlyList<ColoredSegment>> rows = HtopBar.Layout(
            items,
            width: 18,
            out IReadOnlyList<HtopHitbox> hitboxes);

        Assert.IsTrue(rows.Count >= 2);
        Assert.AreEqual(3, hitboxes.Count);

        const int barStartRow = 20;
        HtopHitbox first = hitboxes[0];
        HtopHitbox last = hitboxes[2];

        Assert.AreEqual(
            first.ActionId,
            HtopBar.HitTest(hitboxes, barStartRow, first.StartCol, barStartRow + first.RowOffset));
        Assert.IsNull(
            HtopBar.HitTest(hitboxes, barStartRow, first.EndColExclusive, barStartRow + first.RowOffset));
        Assert.AreEqual(
            last.ActionId,
            HtopBar.HitTest(hitboxes, barStartRow, last.StartCol, barStartRow + last.RowOffset));
        Assert.IsNull(
            HtopBar.HitTest(hitboxes, barStartRow, last.StartCol, barStartRow - 1));
    }

    [TestMethod]
    public void CtrlShortcut_UsesCommandOnMacOsAndCtrlElsewhere()
    {
        Assert.AreEqual("Command+Q", HtopBar.CtrlShortcut("Q", isMacOs: true));
        Assert.AreEqual("Command+V", HtopBar.CtrlShortcut("V", isMacOs: true));
        Assert.AreEqual("Command+S", HtopBar.CtrlShortcut("S", isMacOs: true));

        Assert.AreEqual("Ctrl+Q", HtopBar.CtrlShortcut("Q", isMacOs: false));
        Assert.AreEqual("Ctrl+V", HtopBar.CtrlShortcut("V", isMacOs: false));
        Assert.AreEqual("Ctrl+S", HtopBar.CtrlShortcut("S", isMacOs: false));

        string expectedPrefix = OperatingSystem.IsMacOS() ? "Command+" : "Ctrl+";
        Assert.AreEqual(expectedPrefix + "Q", HtopBar.CtrlShortcut("Q"));
    }

    [TestMethod]
    public void SettingsStrings_UsePlatformShortcutName()
    {
        var en = SuperDownload.ConsoleApp.Localization.ConsoleStrings.FromLanguage("en-us");
        string expectedSave = OperatingSystem.IsMacOS() ? "Command+S" : "Ctrl+S";
        string expectedPaste = OperatingSystem.IsMacOS() ? "Command+V" : "Ctrl+V";

        StringAssert.Contains(en.SettingsEditorResetNotice, expectedSave);
        StringAssert.Contains(en.SettingsEditorInlineEditHint, expectedPaste);
    }
}
