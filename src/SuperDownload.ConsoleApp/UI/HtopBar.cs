using System;
using System.Collections.Generic;

namespace SuperDownload.ConsoleApp.UI
{
    /// <summary>
    /// Definition of an interactive item in an htop-style function bar.
    /// htop 风格底部功能栏中的可交互项定义。
    /// </summary>
    public readonly record struct HtopItem(
        string Key,
        string Label,
        string ActionId,
        bool Enabled = true,
        string? SuffixText = null,
        Rgb? SuffixFg = null,
        Rgb? SuffixBg = null,
        ConsoleColor? SuffixFallbackFg = null,
        ConsoleColor? SuffixFallbackBg = null);

    /// <summary>
    /// Clickable bounding region for a rendered <see cref="HtopItem"/>, supporting multi-row wrapped bars.
    /// 已渲染 <see cref="HtopItem"/> 的可点击区域，支持多行自动折行功能栏。
    /// </summary>
    public readonly record struct HtopHitbox(int RowOffset, int StartCol, int EndColExclusive, string ActionId);

    /// <summary>
    /// Layout and rendering helpers for Linux <c>htop</c>-style function bars, title headers, and meters.
    /// Linux <c>htop</c> 风格功能栏、标题栏与仪表条的布局和渲染工具。
    /// </summary>
    public static class HtopBar
    {
        private static readonly Rgb TitleBarBg = new(30, 58, 95);
        private static readonly Rgb TitleBarGreenBg = new(20, 83, 45);
        private static readonly Rgb TitleBarWarningBg = new(146, 64, 14);
        private static readonly Rgb TitleBarRedBg = new(127, 29, 29);
        private static readonly Rgb InactiveTabBg = new(31, 41, 55);
        private static readonly Rgb HoverTabBg = new(55, 72, 98);
        private static readonly Rgb ToggleYesBg = new(10, 46, 24);
        private static readonly Rgb ToggleYesFg = new(74, 222, 128);
        private static readonly Rgb ToggleNoBg = new(56, 12, 12);
        private static readonly Rgb ToggleNoFg = new(255, 92, 92);

        /// <summary>
        /// Formats a primary-modifier shortcut label (e.g., <c>Command+Q</c> on macOS, <c>Ctrl+Q</c> elsewhere).
        /// 格式化主修饰键快捷键名称（macOS 显示为 <c>Command+...</c>，其他平台显示为 <c>Ctrl+...</c>）。
        /// </summary>
        public static string CtrlShortcut(string keySuffix) =>
            CtrlShortcut(keySuffix, OperatingSystem.IsMacOS());

        /// <summary>
        /// Formats a primary-modifier shortcut label for the specified platform.
        /// 按指定平台格式化主修饰键快捷键名称。
        /// </summary>
        public static string CtrlShortcut(string keySuffix, bool isMacOs) =>
            isMacOs ? $"Command+{keySuffix}" : $"Ctrl+{keySuffix}";

        /// <summary>
        /// Creates a clickable boolean toggle item whose trailing Yes/No value is highlighted in high-contrast green/red.
        /// 创建底部任务栏开关项，尾部“是/否”分别以高对比度绿色/红色高亮显示。
        /// </summary>
        public static HtopItem CreateBooleanToggleItem(
            string key,
            string labelPrefix,
            string actionId,
            bool value,
            string yesText,
            string noText)
        {
            string valueText = value ? yesText : noText;
            return new HtopItem(
                Key: key,
                Label: labelPrefix.TrimEnd(),
                ActionId: actionId,
                Enabled: true,
                SuffixText: $" {valueText} ",
                SuffixFg: value ? ToggleYesFg : ToggleNoFg,
                SuffixBg: value ? ToggleYesBg : ToggleNoBg,
                SuffixFallbackFg: value ? ConsoleColor.Green : ConsoleColor.Red,
                SuffixFallbackBg: ConsoleColor.Black);
        }

        /// <summary>
        /// Resolves which <see cref="HtopHitbox"/> (if any) contains the mouse coordinates <paramref name="x"/>, <paramref name="y"/>.
        /// 解析鼠标坐标 <paramref name="x"/>、<paramref name="y"/> 命中的 <see cref="HtopHitbox"/> 动作标识；未命中则返回 <c>null</c>。
        /// </summary>
        public static string? HitTest(
            IReadOnlyList<HtopHitbox>? hitboxes,
            int barStartRow,
            int x,
            int y,
            int windowTop = 0)
        {
            if (hitboxes == null || hitboxes.Count == 0 || barStartRow < 0)
            {
                return null;
            }

            int viewportY = y - windowTop;
            for (int i = 0; i < hitboxes.Count; i++)
            {
                HtopHitbox hb = hitboxes[i];
                int targetRow = barStartRow + hb.RowOffset;
                int targetViewportRow = targetRow - windowTop;
                if ((y == targetRow || viewportY == targetRow || y == targetViewportRow) &&
                    x >= hb.StartCol &&
                    x < hb.EndColExclusive)
                {
                    return hb.ActionId;
                }
            }

            return null;
        }

        /// <summary>
        /// Lays out <paramref name="items"/> in authentic Linux <c>htop</c> style, automatically wrapping onto
        /// multiple rows when the terminal width is narrow and recording clickable hitboxes for every enabled item.
        /// 按正宗 Linux <c>htop</c> 风格排版功能项，在窄终端下自动多行折行，并为每个启用项记录可点击命中区域。
        /// </summary>
        public static IReadOnlyList<IReadOnlyList<ColoredSegment>> Layout(
            IReadOnlyList<HtopItem> items,
            int width,
            out IReadOnlyList<HtopHitbox> hitboxes,
            string? hoveredActionId = null)
        {
            var hitboxList = new List<HtopHitbox>();
            hitboxes = hitboxList;

            if (width <= 0 || items == null || items.Count == 0)
            {
                return Array.Empty<IReadOnlyList<ColoredSegment>>();
            }

            var rows = new List<IReadOnlyList<ColoredSegment>>();
            var currentRow = new List<ColoredSegment>();
            int rowOffset = 0;
            int currentCol = 0;

            for (int i = 0; i < items.Count; i++)
            {
                HtopItem item = items[i];
                bool isLastItem = i == items.Count - 1;
                bool isHovered = item.Enabled &&
                                 !string.IsNullOrEmpty(hoveredActionId) &&
                                 string.Equals(item.ActionId, hoveredActionId, StringComparison.Ordinal);

                string keyText = item.Key ?? string.Empty;
                string suffixText = item.SuffixText ?? string.Empty;
                string rawLabel = item.Label ?? string.Empty;
                string prefixText = $" {rawLabel}";
                string trailingText = isLastItem ? string.Empty : " ";
                int itemTotalWidth = TextWidth.Measure(keyText) +
                                     TextWidth.Measure(prefixText) +
                                     TextWidth.Measure(suffixText) +
                                     TextWidth.Measure(trailingText);

                // Wrap onto a new row if this item doesn't fit on the current non-empty row.
                // 若当前行已有内容且放不下该项，则自动折行到下一行。
                if (currentCol > 0 && currentCol + itemTotalWidth > width)
                {
                    rows.Add(currentRow);
                    currentRow = new List<ColoredSegment>();
                    rowOffset++;
                    currentCol = 0;
                }

                int itemStartCol = currentCol;

                string fittedKey = TextWidth.Fit(keyText, width - currentCol, padRight: false);
                int keyWidth = TextWidth.Measure(fittedKey);
                if (keyWidth > 0)
                {
                    currentRow.Add(new ColoredSegment(
                        fittedKey,
                        Fg: isHovered ? UIColors.White : (item.Enabled ? UIColors.HtopKeyFg : UIColors.DarkGray),
                        Bg: null,
                        Bold: isHovered,
                        FallbackFg: isHovered ? ConsoleColor.White : (item.Enabled ? ConsoleColor.Gray : ConsoleColor.DarkGray),
                        FallbackBg: null));
                    currentCol += keyWidth;
                }

                if (currentCol < width)
                {
                    bool extendCyanToEdge = isLastItem && item.Enabled && rowOffset == 0;
                    string effectiveTrailing = isLastItem && rowOffset > 0 ? " " : trailingText;

                    if (!string.IsNullOrEmpty(suffixText))
                    {
                        Rgb baseFg = item.Enabled
                            ? (isHovered ? UIColors.TaskbarHoverFg : UIColors.TaskbarFg)
                            : UIColors.DarkGray;
                        Rgb? baseBg = item.Enabled
                            ? (isHovered ? UIColors.TaskbarHoverBg : UIColors.TaskbarBg)
                            : null;
                        ConsoleColor baseFallbackFg = item.Enabled
                            ? (isHovered ? UIColors.TaskbarHoverFallbackFg : UIColors.TaskbarFallbackFg)
                            : ConsoleColor.DarkGray;
                        ConsoleColor? baseFallbackBg = item.Enabled
                            ? (isHovered ? UIColors.TaskbarHoverFallbackBg : UIColors.TaskbarFallbackBg)
                            : null;

                        string fittedPrefix = TextWidth.Fit(prefixText, width - currentCol, padRight: false);
                        int prefixCols = TextWidth.Measure(fittedPrefix);
                        if (prefixCols > 0)
                        {
                            currentRow.Add(new ColoredSegment(
                                fittedPrefix,
                                Fg: baseFg,
                                Bg: baseBg,
                                Bold: isHovered && item.Enabled,
                                FallbackFg: baseFallbackFg,
                                FallbackBg: baseFallbackBg));
                            currentCol += prefixCols;
                        }

                        if (currentCol < width)
                        {
                            string fittedSuffix = TextWidth.Fit(suffixText, width - currentCol, padRight: false);
                            int suffixCols = TextWidth.Measure(fittedSuffix);
                            if (suffixCols > 0)
                            {
                                currentRow.Add(new ColoredSegment(
                                    fittedSuffix,
                                    Fg: item.Enabled ? (item.SuffixFg ?? baseFg) : UIColors.DarkGray,
                                    Bg: item.Enabled ? (item.SuffixBg ?? baseBg) : null,
                                    Bold: item.Enabled,
                                    FallbackFg: item.Enabled ? (item.SuffixFallbackFg ?? baseFallbackFg) : ConsoleColor.DarkGray,
                                    FallbackBg: item.Enabled ? (item.SuffixFallbackBg ?? baseFallbackBg) : null));
                                currentCol += suffixCols;
                            }
                        }

                        if (currentCol < width && (effectiveTrailing.Length > 0 || extendCyanToEdge))
                        {
                            string fittedTrailing = TextWidth.Fit(effectiveTrailing, width - currentCol, padRight: extendCyanToEdge);
                            int trailingCols = TextWidth.Measure(fittedTrailing);
                            if (trailingCols > 0)
                            {
                                currentRow.Add(new ColoredSegment(
                                    fittedTrailing,
                                    Fg: baseFg,
                                    Bg: baseBg,
                                    Bold: isHovered && item.Enabled,
                                    FallbackFg: baseFallbackFg,
                                    FallbackBg: baseFallbackBg));
                                currentCol += trailingCols;
                            }
                        }
                    }
                    else
                    {
                        string effectiveLabel = prefixText + effectiveTrailing;
                        string fittedLabel = TextWidth.Fit(effectiveLabel, width - currentCol, padRight: extendCyanToEdge);
                        int labelWidth = TextWidth.Measure(fittedLabel);
                        if (labelWidth > 0)
                        {
                            if (item.Enabled)
                            {
                                currentRow.Add(new ColoredSegment(
                                    fittedLabel,
                                    Fg: isHovered ? UIColors.TaskbarHoverFg : UIColors.TaskbarFg,
                                    Bg: isHovered ? UIColors.TaskbarHoverBg : UIColors.TaskbarBg,
                                    Bold: isHovered,
                                    FallbackFg: isHovered ? UIColors.TaskbarHoverFallbackFg : UIColors.TaskbarFallbackFg,
                                    FallbackBg: isHovered ? UIColors.TaskbarHoverFallbackBg : UIColors.TaskbarFallbackBg));
                            }
                            else
                            {
                                currentRow.Add(new ColoredSegment(
                                    fittedLabel,
                                    Fg: UIColors.DarkGray,
                                    Bg: null,
                                    Bold: false,
                                    FallbackFg: ConsoleColor.DarkGray,
                                    FallbackBg: null));
                            }

                            currentCol += labelWidth;
                        }
                    }
                }

                if (item.Enabled && currentCol > itemStartCol)
                {
                    hitboxList.Add(new HtopHitbox(rowOffset, itemStartCol, currentCol, item.ActionId));
                }
            }

            if (currentRow.Count > 0)
            {
                rows.Add(currentRow);
            }

            return rows;
        }

        /// <summary>
        /// Lays out <paramref name="items"/> as an <c>htop</c>-style top section tab bar with key hints,
        /// highlighting the item matching <paramref name="activeActionId"/> and wrapping onto multiple rows on narrow terminals.
        /// 按 <c>htop</c> 风格排版带快捷键的顶部栏目页签栏，高亮当前激活项，并在窄终端下自动折行。
        /// </summary>
        public static IReadOnlyList<IReadOnlyList<ColoredSegment>> LayoutTabs(
            IReadOnlyList<HtopItem> items,
            string? activeActionId,
            int width,
            out IReadOnlyList<HtopHitbox> hitboxes,
            string? hoveredActionId = null)
        {
            var hitboxList = new List<HtopHitbox>();
            hitboxes = hitboxList;

            if (width <= 0 || items == null || items.Count == 0)
            {
                return Array.Empty<IReadOnlyList<ColoredSegment>>();
            }

            var rows = new List<IReadOnlyList<ColoredSegment>>();
            var currentRow = new List<ColoredSegment>();
            int rowOffset = 0;
            int currentCol = 0;

            for (int i = 0; i < items.Count; i++)
            {
                HtopItem item = items[i];
                bool isActive = !string.IsNullOrEmpty(activeActionId) &&
                                string.Equals(item.ActionId, activeActionId, StringComparison.Ordinal);
                bool isHovered = item.Enabled &&
                                 !string.IsNullOrEmpty(hoveredActionId) &&
                                 string.Equals(item.ActionId, hoveredActionId, StringComparison.Ordinal);

                string keyText = item.Key ?? string.Empty;
                string labelText = $" {item.Label ?? string.Empty} ";
                int sepWidth = currentCol > 0 ? 1 : 0;
                int itemTotalWidth = TextWidth.Measure(keyText) + TextWidth.Measure(labelText);

                if (currentCol > 0 && currentCol + sepWidth + itemTotalWidth > width)
                {
                    rows.Add(currentRow);
                    currentRow = new List<ColoredSegment>();
                    rowOffset++;
                    currentCol = 0;
                    sepWidth = 0;
                }

                if (sepWidth > 0)
                {
                    currentRow.Add(new ColoredSegment(" ", UIColors.DarkGray, null, Bold: false, FallbackFg: ConsoleColor.DarkGray));
                    currentCol += 1;
                }

                int itemStartCol = currentCol;

                string fittedKey = TextWidth.Fit(keyText, width - currentCol, padRight: false);
                int keyWidth = TextWidth.Measure(fittedKey);
                if (keyWidth > 0)
                {
                    currentRow.Add(new ColoredSegment(
                        fittedKey,
                        Fg: isActive || isHovered ? UIColors.White : (item.Enabled ? UIColors.HtopKeyFg : UIColors.DarkGray),
                        Bg: null,
                        Bold: isActive || isHovered,
                        FallbackFg: isActive || isHovered ? ConsoleColor.White : (item.Enabled ? ConsoleColor.Gray : ConsoleColor.DarkGray),
                        FallbackBg: null));
                    currentCol += keyWidth;
                }

                if (currentCol < width)
                {
                    string fittedLabel = TextWidth.Fit(labelText, width - currentCol, padRight: false);
                    int labelWidth = TextWidth.Measure(fittedLabel);
                    if (labelWidth > 0)
                    {
                        if (isActive)
                        {
                            currentRow.Add(new ColoredSegment(
                                fittedLabel,
                                Fg: isHovered ? UIColors.TaskbarHoverFg : UIColors.TaskbarFg,
                                Bg: isHovered ? UIColors.TaskbarHoverBg : UIColors.TaskbarBg,
                                Bold: true,
                                FallbackFg: isHovered ? UIColors.TaskbarHoverFallbackFg : UIColors.TaskbarFallbackFg,
                                FallbackBg: isHovered ? UIColors.TaskbarHoverFallbackBg : UIColors.TaskbarFallbackBg));
                        }
                        else if (isHovered)
                        {
                            currentRow.Add(new ColoredSegment(
                                fittedLabel,
                                Fg: UIColors.White,
                                Bg: HoverTabBg,
                                Bold: true,
                                FallbackFg: ConsoleColor.White,
                                FallbackBg: ConsoleColor.Blue));
                        }
                        else if (item.Enabled)
                        {
                            currentRow.Add(new ColoredSegment(
                                fittedLabel,
                                Fg: UIColors.Gray,
                                Bg: InactiveTabBg,
                                Bold: false,
                                FallbackFg: ConsoleColor.Gray,
                                FallbackBg: ConsoleColor.DarkGray));
                        }
                        else
                        {
                            currentRow.Add(new ColoredSegment(
                                fittedLabel,
                                Fg: UIColors.DarkGray,
                                Bg: null,
                                Bold: false,
                                FallbackFg: ConsoleColor.DarkGray,
                                FallbackBg: null));
                        }

                        currentCol += labelWidth;
                    }
                }

                if (item.Enabled && currentCol > itemStartCol)
                {
                    hitboxList.Add(new HtopHitbox(rowOffset, itemStartCol, currentCol, item.ActionId));
                }
            }

            if (currentRow.Count > 0)
            {
                rows.Add(currentRow);
            }

            return rows;
        }

        /// <summary>
        /// Builds a crisp <c>htop</c>-style header title bar spanning <paramref name="width"/> columns.
        /// 构建横跨 <paramref name="width"/> 列的清晰 <c>htop</c> 风格顶部标题栏。
        /// </summary>
        public static IReadOnlyList<ColoredSegment> Title(string text, int width)
        {
            return BuildTitle(text, width, TitleBarBg, ConsoleColor.DarkBlue);
        }

        /// <summary>
        /// Builds a dark-green <c>htop</c>-style header title bar for success states.
        /// 构建用于成功状态的深绿底 <c>htop</c> 风格顶部标题栏。
        /// </summary>
        public static IReadOnlyList<ColoredSegment> TitleGreen(string text, int width)
        {
            return BuildTitle(text, width, TitleBarGreenBg, ConsoleColor.DarkGreen);
        }

        /// <summary>
        /// Builds a dark-amber <c>htop</c>-style header title bar for warning states.
        /// 构建用于警告状态的深琥珀底 <c>htop</c> 风格顶部标题栏。
        /// </summary>
        public static IReadOnlyList<ColoredSegment> TitleWarning(string text, int width)
        {
            return BuildTitle(text, width, TitleBarWarningBg, ConsoleColor.DarkYellow);
        }

        /// <summary>
        /// Builds a dark-red <c>htop</c>-style header title bar for failure states.
        /// 构建用于失败状态的深红底 <c>htop</c> 风格顶部标题栏。
        /// </summary>
        public static IReadOnlyList<ColoredSegment> TitleRed(string text, int width)
        {
            return BuildTitle(text, width, TitleBarRedBg, ConsoleColor.DarkRed);
        }

        private static IReadOnlyList<ColoredSegment> BuildTitle(
            string text,
            int width,
            Rgb background,
            ConsoleColor fallbackBackground)
        {
            if (width <= 0)
            {
                return Array.Empty<ColoredSegment>();
            }

            string raw = string.IsNullOrEmpty(text) ? string.Empty : $" {text}";
            string content = TextWidth.Measure(raw) > width
                ? TextWidth.Ellipsize(raw, width)
                : raw;
            string padded = TextWidth.Fit(content, width, padRight: true);

            return
            [
                new ColoredSegment(
                    padded,
                    Fg: UIColors.White,
                    Bg: background,
                    Bold: true,
                    FallbackFg: ConsoleColor.White,
                    FallbackBg: fallbackBackground)
            ];
        }

        /// <summary>
        /// Builds a native <c>htop</c>-style meter such as <c>CPU[||||      12.3%]</c>.
        /// 构建原生 <c>htop</c> 风格仪表条，例如 <c>CPU[||||      12.3%]</c>。
        /// </summary>
        public static IReadOnlyList<ColoredSegment> Meter(
            string label,
            double percent,
            string rightText,
            int barWidth,
            Rgb fillColor)
        {
            var segments = new List<ColoredSegment>(6);

            if (!string.IsNullOrEmpty(label))
            {
                segments.Add(new ColoredSegment(
                    label,
                    Fg: UIColors.HtopCyan,
                    Bg: null,
                    Bold: true,
                    FallbackFg: ConsoleColor.Cyan));
            }

            segments.Add(new ColoredSegment(
                "[",
                Fg: UIColors.White,
                Bg: null,
                Bold: true,
                FallbackFg: ConsoleColor.White));

            int interiorWidth = Math.Max(1, barWidth);
            string fittedRight = TextWidth.Fit(rightText ?? string.Empty, interiorWidth, padRight: false);
            int rightWidth = TextWidth.Measure(fittedRight);
            int maxFillCols = Math.Max(0, interiorWidth - rightWidth);

            double clampedPercent = double.IsNaN(percent) || double.IsInfinity(percent)
                ? 0.0
                : Math.Clamp(percent, 0.0, 100.0);

            int desiredFillCols = (int)Math.Round(clampedPercent / 100.0 * interiorWidth);
            int fillCols = Math.Clamp(desiredFillCols, 0, maxFillCols);
            int emptyCols = Math.Max(0, interiorWidth - fillCols - rightWidth);

            if (fillCols > 0)
            {
                segments.Add(new ColoredSegment(
                    new string('|', fillCols),
                    Fg: fillColor,
                    Bg: null,
                    Bold: false,
                    FallbackFg: AnsiWriter.ApproximateConsoleColor(fillColor)));
            }

            if (emptyCols > 0)
            {
                segments.Add(new ColoredSegment(
                    new string(' ', emptyCols),
                    Fg: UIColors.DarkGray,
                    Bg: null,
                    Bold: false,
                    FallbackFg: ConsoleColor.DarkGray));
            }

            if (rightWidth > 0)
            {
                segments.Add(new ColoredSegment(
                    fittedRight,
                    Fg: UIColors.Gray,
                    Bg: null,
                    Bold: false,
                    FallbackFg: ConsoleColor.Gray));
            }

            segments.Add(new ColoredSegment(
                "]",
                Fg: UIColors.White,
                Bg: null,
                Bold: true,
                FallbackFg: ConsoleColor.White));

            return segments;
        }
    }
}
