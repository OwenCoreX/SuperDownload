using System;
using System.Collections.Generic;
using System.Text;
using SuperDownload.ConsoleApp.Localization;

namespace SuperDownload.ConsoleApp.UI
{
    /// <summary>
    /// Immutable HSL gradient configuration generated once per application startup for the ASCII banner.
    /// 启动时生成的不可变 HSL 渐变配色参数，用于渲染 ASCII 艺术字 Banner。
    /// </summary>
    public readonly record struct BannerGradientPalette(
        double StartHue,
        double HueOffset,
        double Saturation,
        double Lightness)
    {
        public const double MinHueOffsetDegrees = 80.0;
        public const double MaxHueOffsetDegrees = 160.0;
        public const double MinSaturation = 0.85;
        public const double MaxSaturation = 0.92;
        public const double MinLightness = 0.60;
        public const double MaxLightness = 0.66;

        /// <summary>
        /// Generates a high-contrast, dark-terminal-friendly random HSL gradient palette.
        /// 随机生成适合深色终端背景、高饱和且过渡丝滑的 HSL 渐变配色方案。
        /// </summary>
        public static BannerGradientPalette CreateRandom(Random? random = null)
        {
            Random rng = random ?? Random.Shared;

            double startHue = rng.NextDouble() * 360.0;
            double offsetMagnitude = MinHueOffsetDegrees + rng.NextDouble() * (MaxHueOffsetDegrees - MinHueOffsetDegrees);
            double direction = rng.Next(2) == 0 ? 1.0 : -1.0;
            double hueOffset = offsetMagnitude * direction;

            double saturation = MinSaturation + rng.NextDouble() * (MaxSaturation - MinSaturation);
            double lightness = MinLightness + rng.NextDouble() * (MaxLightness - MinLightness);

            return new BannerGradientPalette(startHue, hueOffset, saturation, lightness);
        }
    }

    /// <summary>
    /// Pure HSL color math and ANSI 24-bit TrueColor renderer for the startup ASCII art banner.
    /// 启动 ASCII 艺术字 Banner 的纯函数 HSL 色彩计算与 ANSI 24 位真彩色渲染器。
    /// </summary>
    public static class BannerGradientRenderer
    {
        /// <summary>
        /// Horizontal shift weight per row to align the gradient angle with slanted ASCII lettering.
        /// 每行的水平倾斜系数，使斜向渐变贴合斜体 ASCII 艺术字的视觉走势。
        /// </summary>
        public const double DiagonalRowSlope = 2.5;

        /// <summary>
        /// Wraps any hue angle in degrees into the canonical <c>[0, 360)</c> interval.
        /// 将任意色相角度规范化到 <c>[0, 360)</c> 区间内。
        /// </summary>
        public static double NormalizeHue(double hue)
        {
            double wrapped = hue % 360.0;
            if (wrapped < 0.0)
            {
                wrapped += 360.0;
            }

            // Avoid negative zero and floating-point wrap edge (e.g. -1e-17 + 360.0 == 360.0).
            if (wrapped == 0.0 || wrapped >= 360.0)
            {
                return 0.0;
            }

            return wrapped;
        }

        /// <summary>
        /// Converts an HSL color (<paramref name="hue"/> in degrees, <paramref name="saturation"/> and
        /// <paramref name="lightness"/> in <c>[0, 1]</c>) to 24-bit <see cref="Rgb"/>.
        /// 将 HSL 颜色（色相为角度，饱和度与亮度范围为 <c>[0, 1]</c>）转换为 24 位 <see cref="Rgb"/>。
        /// </summary>
        public static Rgb HslToRgb(double hue, double saturation, double lightness)
        {
            double h = NormalizeHue(hue);
            double s = Math.Clamp(saturation, 0.0, 1.0);
            double l = Math.Clamp(lightness, 0.0, 1.0);

            double c = (1.0 - Math.Abs(2.0 * l - 1.0)) * s;
            double x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
            double m = l - c * 0.5;

            double r1;
            double g1;
            double b1;

            if (h < 60.0)
            {
                (r1, g1, b1) = (c, x, 0.0);
            }
            else if (h < 120.0)
            {
                (r1, g1, b1) = (x, c, 0.0);
            }
            else if (h < 180.0)
            {
                (r1, g1, b1) = (0.0, c, x);
            }
            else if (h < 240.0)
            {
                (r1, g1, b1) = (0.0, x, c);
            }
            else if (h < 300.0)
            {
                (r1, g1, b1) = (x, 0.0, c);
            }
            else
            {
                (r1, g1, b1) = (c, 0.0, x);
            }

            byte r = (byte)Math.Clamp((int)Math.Round((r1 + m) * 255.0), 0, 255);
            byte g = (byte)Math.Clamp((int)Math.Round((g1 + m) * 255.0), 0, 255);
            byte b = (byte)Math.Clamp((int)Math.Round((b1 + m) * 255.0), 0, 255);

            return new Rgb(r, g, b);
        }

        /// <summary>
        /// Directly interpolates within HSL space at progress <paramref name="t"/> (clamped to <c>[0, 1]</c>)
        /// so saturation and lightness remain vivid across wide hue spans without muddy midpoints.
        /// 在 HSL 空间按进度 <paramref name="t"/>（限制在 <c>[0, 1]</c>）直接插值，避免大跨度色相过渡时中间发灰。
        /// </summary>
        public static Rgb InterpolateHsl(BannerGradientPalette palette, double t)
        {
            double clampedT = Math.Clamp(t, 0.0, 1.0);
            double hue = NormalizeHue(palette.StartHue + palette.HueOffset * clampedT);
            return HslToRgb(hue, palette.Saturation, palette.Lightness);
        }

        /// <summary>
        /// Computes the slightly slanted diagonal gradient progress <c>t</c> in <c>[0, 1]</c> for a banner cell.
        /// 计算 Banner 字符坐标对应的带轻微倾角的斜向渐变进度 <c>t</c>（范围 <c>[0, 1]</c>）。
        /// </summary>
        public static double CalculateDiagonalProgress(int row, int col, int maxWidth, int lineCount)
        {
            double denominator = Math.Max(1.0, maxWidth + lineCount * DiagonalRowSlope - 1.0);
            double t = (col + row * DiagonalRowSlope) / denominator;
            return Math.Clamp(t, 0.0, 1.0);
        }

        /// <summary>
        /// Determines whether ANSI 24-bit TrueColor output should be emitted for the banner.
        /// 判断当前终端环境是否适合输出 ANSI 24 位真彩色 Banner。
        /// </summary>
        public static bool CanUseAnsiColor(
            bool isOutputRedirected,
            bool isVtEnabled,
            Func<string, string?>? getEnv = null)
        {
            if (isOutputRedirected || !isVtEnabled)
            {
                return false;
            }

            return !IsNoColorOrDumbTerminal(getEnv);
        }

        /// <summary>
        /// Checks whether the environment explicitly opts out of color via <c>NO_COLOR</c> or <c>TERM=dumb</c>.
        /// 检查环境变量是否通过 <c>NO_COLOR</c> 或 <c>TERM=dumb</c> 禁用了颜色输出。
        /// </summary>
        public static bool IsNoColorOrDumbTerminal(Func<string, string?>? getEnv = null)
        {
            Func<string, string?> env = getEnv ?? Environment.GetEnvironmentVariable;
            if (!string.IsNullOrEmpty(env("NO_COLOR")))
            {
                return true;
            }

            string? term = env("TERM")?.Trim();
            return string.Equals(term, "dumb", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Renders a single-line string with a smooth horizontal HSL gradient using the given <paramref name="palette"/>.
        /// 使用指定配色方案将单行文本渲染为平滑的水平 HSL 24 位真彩色渐变。
        /// </summary>
        public static string RenderAnsiGradientText(
            string text,
            BannerGradientPalette palette,
            bool bold = false)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            var sb = new StringBuilder(text.Length * 20 + 8);
            if (bold)
            {
                sb.Append("\x1b[1m");
            }

            int lastIndex = text.Length - 1;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch == ' ')
                {
                    sb.Append(' ');
                    continue;
                }

                double t = lastIndex > 0 ? (double)i / lastIndex : 0.0;
                Rgb rgb = InterpolateHsl(palette, t);
                sb.Append("\x1b[38;2;")
                    .Append(rgb.R).Append(';')
                    .Append(rgb.G).Append(';')
                    .Append(rgb.B).Append('m')
                    .Append(ch);
            }

            sb.Append("\x1b[0m");
            return sb.ToString();
        }

        /// <summary>
        /// Renders all banner lines into a single ANSI 24-bit TrueColor string using one <see cref="StringBuilder"/>.
        /// Spaces are left uncolored to minimize escape sequence overhead, and each line ends with <c>\x1b[0m</c>.
        /// 使用单个 <see cref="StringBuilder"/> 将全部 Banner 行一次性拼装为 ANSI 24 位真彩色字符串；
        /// 空格字符跳过着色以减少冗余转义符，每行末尾以 <c>\x1b[0m</c> 重置颜色。
        /// </summary>
        public static string RenderAnsiBanner(
            IReadOnlyList<string> lines,
            BannerGradientPalette palette,
            int maxColumns,
            string? newLine = null)
        {
            ArgumentNullException.ThrowIfNull(lines);

            if (lines.Count == 0 || maxColumns <= 0)
            {
                return string.Empty;
            }

            int maxWidth = 0;
            for (int i = 0; i < lines.Count; i++)
            {
                if (lines[i].Length > maxWidth)
                {
                    maxWidth = lines[i].Length;
                }
            }

            string nl = newLine ?? Environment.NewLine;
            var sb = new StringBuilder(lines.Count * (Math.Min(maxWidth, maxColumns) * 20 + 8));

            for (int row = 0; row < lines.Count; row++)
            {
                string line = lines[row];
                int len = Math.Min(line.Length, maxColumns);

                for (int col = 0; col < len; col++)
                {
                    char ch = line[col];
                    if (ch == ' ')
                    {
                        sb.Append(' ');
                        continue;
                    }

                    double t = CalculateDiagonalProgress(row, col, maxWidth, lines.Count);
                    Rgb rgb = InterpolateHsl(palette, t);
                    sb.Append("\x1b[38;2;")
                        .Append(rgb.R).Append(';')
                        .Append(rgb.G).Append(';')
                        .Append(rgb.B).Append('m')
                        .Append(ch);
                }

                sb.Append("\x1b[0m").Append(nl);
            }

            return sb.ToString();
        }

        /// <summary>
        /// Formats a 24-bit <see cref="Rgb"/> value as an uppercase hexadecimal string (e.g. <c>#38BDF8</c>).
        /// 将 24 位 <see cref="Rgb"/> 颜色格式化为纯大写十六进制字符串（如 <c>#38BDF8</c>）。
        /// </summary>
        public static string FormatHex(Rgb rgb)
        {
            return $"#{rgb.R:X2}{rgb.G:X2}{rgb.B:X2}";
        }

        /// <summary>
        /// Number of fine-grained hue sectors on the 360-degree color wheel (2 degrees per named color).
        /// 360° 色相环的精细命名分区总数（每 2° 对应一种颜色名称，共 180 种）。
        /// </summary>
        public const int NamedHueCount = 180;

        private static readonly (string En, string ZhCn, string ZhTw)[] HueColorNames =
        [
            // 0° - 60°: Red -> Coral -> Vermilion -> Orange -> Amber -> Gold
            ("Crimson Rose", "绯红玫瑰", "緋紅玫瑰"),        // 0°   - 2°
            ("Ruby Red", "红宝石色", "紅寶石色"),            // 2°   - 4°
            ("Pomegranate Red", "石榴红", "石榴紅"),         // 4°   - 6°
            ("Coral Red", "珊瑚红", "珊瑚紅"),               // 6°   - 8°
            ("Poppy Red", "虞美人红", "虞美人紅"),           // 8°   - 10°
            ("Scarlet Flame", "猩红烈焰", "猩紅烈焰"),       // 10°  - 12°
            ("Tomato Red", "番茄红", "番茄紅"),              // 12°  - 14°
            ("Cinnabar Red", "辰砂红", "辰砂紅"),            // 14°  - 16°
            ("Salmon Coral", "三文鱼红", "鮭魚紅"),          // 16°  - 18°
            ("Vermilion", "朱红色", "朱紅色"),               // 18°  - 20°
            ("Blood Orange", "血橙红", "血橙紅"),            // 20°  - 22°
            ("Flame Orange", "焰橙色", "焰橙色"),            // 22°  - 24°
            ("Persimmon Orange", "柿子橙", "柿子橙"),        // 24°  - 26°
            ("Papaya Orange", "木瓜橙", "木瓜橙"),           // 26°  - 28°
            ("Sunset Coral", "落日珊瑚", "落日珊瑚"),        // 28°  - 30°
            ("Tangerine", "橘橙色", "橘橙色"),               // 30°  - 32°
            ("Mandarin Orange", "柑橘橙", "柑橘橙"),         // 32°  - 34°
            ("Pumpkin Glow", "南瓜橙", "南瓜橙"),            // 34°  - 36°
            ("Apricot Orange", "杏橙色", "杏橙色"),          // 36°  - 38°
            ("Peach Sun", "蜜桃橙", "蜜桃橙"),               // 38°  - 40°
            ("Cantaloupe", "哈密瓜橙", "哈密瓜橙"),          // 40°  - 42°
            ("Marigold", "万寿菊橙", "萬壽菊橙"),            // 42°  - 44°
            ("Mango Gold", "芒果金橙", "芒果金橙"),          // 44°  - 46°
            ("Saffron Gold", "藏红花金", "藏紅花金"),        // 46°  - 48°
            ("Amber Gold", "琥珀金", "琥珀金"),              // 48°  - 50°
            ("Topaz Gold", "托帕石金", "托帕石金"),          // 50°  - 52°
            ("Sunflower Gold", "向日葵金", "向日葵金"),      // 52°  - 54°
            ("Honey Gold", "蜂蜜金", "蜂蜜金"),              // 54°  - 56°
            ("Dandelion Gold", "蒲公英黄", "蒲公英黃"),      // 56°  - 58°
            ("Citrine Gold", "黄水晶金", "黃水晶金"),        // 58°  - 60°

            // 60° - 120°: Yellow -> Lemon -> Chartreuse -> Lime -> Meadow Green
            ("Sunshine Yellow", "阳光黄", "陽光黃"),         // 60°  - 62°
            ("Buttercup Yellow", "毛茛黄", "毛茛黃"),        // 62°  - 64°
            ("Narcissus Yellow", "水仙黄", "水仙黃"),        // 64°  - 66°
            ("Lemon Yellow", "柠檬黄", "檸檬黃"),            // 66°  - 68°
            ("Pineapple Yellow", "菠萝黄", "鳳梨黃"),        // 68°  - 70°
            ("Mimosa Yellow", "含羞草黄", "含羞草黃"),       // 70°  - 72°
            ("Canary Yellow", "金丝雀黄", "金絲雀黃"),       // 72°  - 74°
            ("Ginkgo Yellow", "银杏黄", "銀杏黃"),           // 74°  - 76°
            ("Yuzu Yellow", "柚子黄", "柚子黃"),             // 76°  - 78°
            ("Pear Yellow", "梨果黄", "梨果黃"),             // 78°  - 80°
            ("Starfruit Yellow", "杨桃黄", "楊桃黃"),        // 80°  - 82°
            ("Pomelo Green", "青柚黄绿", "青柚黃綠"),        // 82°  - 84°
            ("Chartreuse", "黄绿色", "黃綠色"),              // 84°  - 86°
            ("Peridot Green", "橄榄石绿", "橄欖石綠"),       // 86°  - 88°
            ("Willow Bud", "柳芽黄绿", "柳芽黃綠"),          // 88°  - 90°
            ("Lime Zest", "青柠黄", "青檸黃"),               // 90°  - 92°
            ("Key Lime", "青柠绿", "青檸綠"),                // 92°  - 94°
            ("Kiwi Green", "猕猴桃绿", "奇異果綠"),          // 94°  - 96°
            ("Pistachio Green", "开心果绿", "開心果綠"),     // 96°  - 98°
            ("Matcha Dew", "抹茶嫩绿", "抹茶嫩綠"),          // 98°  - 100°
            ("Bamboo Shoot", "竹笋嫩绿", "竹筍嫩綠"),        // 100° - 102°
            ("Firefly Green", "萤火绿", "螢火綠"),           // 102° - 104°
            ("Celadon Bud", "青瓷芽绿", "青瓷芽綠"),         // 104° - 106°
            ("Melon Green", "甜瓜绿", "甜瓜綠"),             // 106° - 108°
            ("Apple Green", "苹果绿", "蘋果綠"),             // 108° - 110°
            ("Green Grape", "青提绿", "青提綠"),             // 110° - 112°
            ("Meadow Green", "草甸绿", "草甸綠"),            // 112° - 114°
            ("Lawn Green", "草坪绿", "草坪綠"),              // 114° - 116°
            ("Clover Green", "三叶草绿", "三葉草綠"),        // 116° - 118°
            ("Pasture Green", "牧草绿", "牧草綠"),           // 118° - 120°

            // 120° - 180°: Verdant -> Emerald -> Jade -> Mint -> Turquoise
            ("Verdant Green", "翠绿", "翠綠"),               // 120° - 122°
            ("Fern Green", "蕨叶绿", "蕨葉綠"),              // 122° - 124°
            ("New Leaf Green", "新叶绿", "新葉綠"),          // 124° - 126°
            ("Leaf Green", "嫩叶绿", "嫩葉綠"),              // 126° - 128°
            ("Shamrock Green", "酢浆草绿", "酢漿草綠"),      // 128° - 130°
            ("Lotus Leaf", "荷叶绿", "荷葉綠"),              // 130° - 132°
            ("Emerald", "翡翠绿", "翡翠綠"),                 // 132° - 134°
            ("Malachite Green", "孔雀石绿", "孔雀石綠"),     // 134° - 136°
            ("Viridian Mist", "铬翠绿", "鉻翠綠"),           // 136° - 138°
            ("Jade Green", "碧玉绿", "碧玉綠"),              // 138° - 140°
            ("Nephrite Green", "和田翠绿", "和田翠綠"),      // 140° - 142°
            ("Bamboo Green", "翠竹绿", "翠竹綠"),            // 142° - 144°
            ("Spring Green", "春芽绿", "春芽綠"),            // 144° - 146°
            ("Dewdrop Green", "朝露绿", "朝露綠"),           // 146° - 148°
            ("Spearmint", "留兰香绿", "留蘭香綠"),           // 148° - 150°
            ("Mint Green", "薄荷绿", "薄荷綠"),              // 150° - 152°
            ("Eucalyptus Mist", "尤加利绿", "尤加利綠"),     // 152° - 154°
            ("Peppermint Ice", "冰薄荷绿", "冰薄荷綠"),      // 154° - 156°
            ("Seafoam Green", "海沫绿", "海沫綠"),           // 156° - 158°
            ("Sea Glass", "海玻璃绿", "海玻璃綠"),           // 158° - 160°
            ("Celadon Sea", "青瓷海绿", "青瓷海綠"),         // 160° - 162°
            ("Aquamarine", "海蓝宝绿", "海藍寶綠"),          // 162° - 164°
            ("Beryl Green", "绿柱石青", "綠柱石青"),         // 164° - 166°
            ("Atoll Green", "环礁碧绿", "環礁碧綠"),         // 166° - 168°
            ("Lagoon Teal", "泻湖青", "瀉湖青"),             // 168° - 170°
            ("Reef Teal", "珊瑚礁青", "珊瑚礁青"),           // 170° - 172°
            ("Kingfisher Teal", "翠鸟青", "翠鳥青"),         // 172° - 174°
            ("Turquoise", "碧青色", "碧青色"),               // 174° - 176°
            ("Robin Egg Cyan", "知更鸟青", "知更鳥青"),      // 176° - 178°
            ("Fjord Cyan", "峡湾青", "峽灣青"),              // 178° - 180°

            // 180° - 240°: Cyan -> Glacier -> Aurora -> Sky -> Azure -> Sapphire -> Cobalt
            ("Pure Cyan", "纯青色", "純青色"),               // 180° - 182°
            ("Crystal Aqua", "水晶青", "水晶青"),            // 182° - 184°
            ("Spring Aqua", "清泉青", "清泉青"),             // 184° - 186°
            ("Glacier Cyan", "冰川青", "冰川青"),            // 186° - 188°
            ("Iceberg Cyan", "冰山青", "冰山青"),            // 188° - 190°
            ("Frost Cyan", "寒霜青", "寒霜青"),              // 190° - 192°
            ("Aurora Cyan", "极光青", "極光青"),             // 192° - 194°
            ("Arctic Cyan", "北极青", "北極青"),             // 194° - 196°
            ("Mist Cyan", "雾青色", "霧青色"),               // 196° - 198°
            ("Sky Cyan", "天青色", "天青色"),                // 198° - 200°
            ("Rainwash Cyan", "雨过天青", "雨過天青"),       // 200° - 202°
            ("Breeze Blue", "微风青蓝", "微風青藍"),         // 202° - 204°
            ("Cerulean", "蔚蓝色", "蔚藍色"),                // 204° - 206°
            ("Capri Blue", "卡普里蓝", "卡普里藍"),          // 206° - 208°
            ("Clear Sky", "澄空蓝", "澄空藍"),               // 208° - 210°
            ("Sky Blue", "天蓝色", "天藍色"),                // 210° - 212°
            ("Cloudbreak Blue", "晴云蓝", "晴雲藍"),         // 212° - 214°
            ("Horizon Blue", "地平线蓝", "地平線藍"),        // 214° - 216°
            ("Azure", "晴空蓝", "晴空藍"),                   // 216° - 218°
            ("Aegean Blue", "爱琴海蓝", "愛琴海藍"),         // 218° - 220°
            ("Ocean Breeze", "海风蓝", "海風藍"),            // 220° - 222°
            ("Sapphire Blue", "宝石蓝", "寶石藍"),           // 222° - 224°
            ("Bluebird", "蓝鸲羽蓝", "藍鴝羽藍"),            // 224° - 226°
            ("Forget-Me-Not", "勿忘我蓝", "勿忘我藍"),       // 226° - 228°
            ("Cornflower Blue", "矢车菊蓝", "矢車菊藍"),     // 228° - 230°
            ("Delphinium Blue", "飞燕草蓝", "飛燕草藍"),     // 230° - 232°
            ("Bluebell", "风铃草蓝", "風鈴草藍"),            // 232° - 234°
            ("Cobalt Blue", "钴蓝色", "鈷藍色"),             // 234° - 236°
            ("Lapis Blue", "青金石蓝", "青金石藍"),          // 236° - 238°
            ("Starlight Blue", "星辉蓝", "星輝藍"),          // 238° - 240°

            // 240° - 300°: Royal Blue -> Periwinkle -> Ultramarine -> Indigo -> Violet -> Orchid
            ("Royal Blue", "皇家蓝", "皇家藍"),              // 240° - 242°
            ("Hyacinth Blue", "风信子蓝", "風信子藍"),       // 242° - 244°
            ("Gentian Blue", "龙胆花蓝", "龍膽花藍"),        // 244° - 246°
            ("Periwinkle", "长春花蓝", "長春花藍"),          // 246° - 248°
            ("Hydrangea Blue", "绣球花蓝", "繡球花藍"),      // 248° - 250°
            ("Twilight Blue", "暮光蓝", "暮光藍"),           // 250° - 252°
            ("Ultramarine", "群青蓝", "群青藍"),             // 252° - 254°
            ("Tanzanite Blue", "坦桑石蓝", "坦桑石藍"),      // 254° - 256°
            ("Dusk Indigo", "晚霞靛蓝", "晚霞靛藍"),         // 256° - 258°
            ("Indigo", "靛蓝色", "靛藍色"),                  // 258° - 260°
            ("Nebula Indigo", "星云靛蓝", "星雲靛藍"),       // 260° - 262°
            ("Morning Glory", "牵牛花紫", "牽牛花紫"),       // 262° - 264°
            ("Blue Violet", "蓝紫罗兰", "藍紫羅蘭"),         // 264° - 266°
            ("Bellflower Purple", "桔梗紫", "桔梗紫"),       // 266° - 268°
            ("Wisteria Purple", "紫藤花紫", "紫藤花紫"),     // 268° - 270°
            ("Iris Purple", "鸢尾紫", "鳶尾紫"),             // 270° - 272°
            ("Verbena Purple", "马鞭草紫", "馬鞭草紫"),      // 272° - 274°
            ("Clematis Purple", "铁线莲紫", "鐵線蓮紫"),     // 274° - 276°
            ("Amethyst", "紫水晶", "紫水晶"),                // 276° - 278°
            ("Crocus Purple", "番红花紫", "番紅花紫"),       // 278° - 280°
            ("Lilac Mist", "丁香紫", "丁香紫"),              // 280° - 282°
            ("Violet", "紫罗兰", "紫羅蘭"),                  // 282° - 284°
            ("Heliotrope", "天芥菜紫", "天芥菜紫"),          // 284° - 286°
            ("Grape Bloom", "葡萄花紫", "葡萄花紫"),         // 286° - 288°
            ("Lavender Purple", "薰衣草紫", "薰衣草紫"),     // 288° - 290°
            ("Heather Purple", "石楠花紫", "石楠花紫"),      // 290° - 292°
            ("Thistle Bloom", "蓟花紫", "薊花紫"),           // 292° - 294°
            ("Orchid", "兰花紫", "蘭花紫"),                  // 294° - 296°
            ("Magnolia Purple", "木兰紫", "木蘭紫"),         // 296° - 298°
            ("Phlox Purple", "福禄考紫", "福祿考紫"),        // 298° - 300°

            // 300° - 360°: Fuchsia -> Magenta -> Peony -> Sakura -> Rose -> Berry -> Watermelon
            ("Fuchsia", "紫红色", "紫紅色"),                 // 300° - 302°
            ("Bougainvillea", "三角梅紫", "九重葛紫"),       // 302° - 304°
            ("Cyclamen", "仙客来紫", "仙客來紫"),            // 304° - 306°
            ("Dragonfruit", "火龙果红", "火龍果紅"),         // 306° - 308°
            ("Rhododendron", "杜鹃紫红", "杜鵑紫紅"),        // 308° - 310°
            ("Azalea Pink", "映山红粉", "映山紅粉"),         // 310° - 312°
            ("Magenta", "洋红色", "洋紅色"),                 // 312° - 314°
            ("Cattleya Pink", "卡特兰粉", "卡特蘭粉"),       // 314° - 316°
            ("Cosmos Pink", "波斯菊粉", "波斯菊粉"),         // 316° - 318°
            ("Peony Pink", "牡丹粉", "牡丹粉"),              // 318° - 320°
            ("Lotus Pink", "荷花粉", "荷花粉"),              // 320° - 322°
            ("Begonia Pink", "海棠粉", "海棠粉"),            // 322° - 324°
            ("Peach Blossom", "桃花粉", "桃花粉"),           // 324° - 326°
            ("Sakura Glow", "樱花粉", "櫻花粉"),             // 326° - 328°
            ("Carnation Pink", "康乃馨粉", "康乃馨粉"),      // 328° - 330°
            ("Flamingo Pink", "火烈鸟粉", "火烈鳥粉"),       // 330° - 332°
            ("Hibiscus Pink", "木槿粉", "木槿粉"),           // 332° - 334°
            ("Camellia Pink", "山茶花粉", "山茶花粉"),       // 334° - 336°
            ("Rose Pink", "玫瑰粉", "玫瑰粉"),               // 336° - 338°
            ("Tourmaline Pink", "碧玺粉", "碧璽粉"),         // 338° - 340°
            ("Lychee Rose", "荔枝玫红", "荔枝玫紅"),         // 340° - 342°
            ("Raspberry", "覆盆子红", "覆盆子紅"),           // 342° - 344°
            ("Cranberry Glow", "蔓越莓红", "蔓越莓紅"),      // 344° - 346°
            ("Guava Pink", "番石榴红", "番石榴紅"),          // 346° - 348°
            ("Strawberry Red", "草莓红", "草莓紅"),          // 348° - 350°
            ("Cherry Red", "樱桃红", "櫻桃紅"),              // 350° - 352°
            ("Redcurrant", "红醋栗红", "紅醋栗紅"),          // 352° - 354°
            ("Watermelon Red", "西瓜红", "西瓜紅"),          // 354° - 356°
            ("Grapefruit Red", "西柚红", "西柚紅"),          // 356° - 358°
            ("Hawthorn Red", "山楂红", "山楂紅")             // 358° - 360°
        ];

        /// <summary>
        /// Resolves a localized, human-friendly color name for a vivid HSL hue angle in degrees
        /// across 180 evenly spaced 2-degree sectors on the color wheel.
        /// 根据高饱和 HSL 色相角度从 180 种精细色相分区（每 2° 一档）中解析本地化颜色名称。
        /// </summary>
        public static string GetHueColorName(double hue, ConsoleStrings? strings = null)
        {
            double normalizedHue = NormalizeHue(hue);
            int index = Math.Clamp((int)(normalizedHue / 2.0), 0, HueColorNames.Length - 1);
            (string en, string zhCn, string zhTw) = HueColorNames[index];

            return strings != null ? strings.T(en, zhCn, zhTw) : en;
        }

        /// <summary>
        /// Formats a color endpoint label as <c>ColorName(#RRGGBB)</c> with uppercase hex.
        /// 将端点颜色格式化为 <c>颜色名称(#RRGGBB)</c>（Hex 纯大写）。
        /// </summary>
        public static string FormatColorLabel(double hue, Rgb rgb, ConsoleStrings? strings = null)
        {
            return $"{GetHueColorName(hue, strings)}({FormatHex(rgb)})";
        }

        /// <summary>
        /// Computes the left and right endpoint labels, their RGB colors, and the spacing needed to align them
        /// to the left and right edges of <paramref name="lineWidth"/>.
        /// 计算左右两端颜色标签、RGB 值以及在 <paramref name="lineWidth"/> 内左右对齐所需的间隔空格数。
        /// </summary>
        public static (string LeftLabel, Rgb LeftRgb, int GapSpaces, string RightLabel, Rgb RightRgb) BuildColorEndpointsLayout(
            BannerGradientPalette palette,
            int lineWidth,
            ConsoleStrings? strings = null)
        {
            Rgb leftRgb = InterpolateHsl(palette, 0.0);
            Rgb rightRgb = InterpolateHsl(palette, 1.0);

            string leftLabel = FormatColorLabel(palette.StartHue, leftRgb, strings);
            string rightLabel = FormatColorLabel(palette.StartHue + palette.HueOffset, rightRgb, strings);

            if (lineWidth <= 0)
            {
                return (string.Empty, leftRgb, 0, string.Empty, rightRgb);
            }

            int leftWidth = TextWidth.Measure(leftLabel);
            int rightWidth = TextWidth.Measure(rightLabel);

            if (leftWidth + 1 + rightWidth <= lineWidth)
            {
                return (leftLabel, leftRgb, lineWidth - leftWidth - rightWidth, rightLabel, rightRgb);
            }

            // Narrow viewport fallback: fit left label first, then remaining budget for right label.
            string fittedLeft = TextWidth.Fit(leftLabel, lineWidth, padRight: false);
            int remaining = lineWidth - TextWidth.Measure(fittedLeft);
            if (remaining <= 1)
            {
                return (fittedLeft, leftRgb, 0, string.Empty, rightRgb);
            }

            string fittedRight = TextWidth.Fit(rightLabel, remaining - 1, padRight: false);
            int gap = fittedRight.Length > 0 ? 1 : 0;
            return (fittedLeft, leftRgb, gap, fittedRight, rightRgb);
        }

        /// <summary>
        /// Renders the ANSI 24-bit TrueColor endpoint caption line directly below the banner,
        /// with the left endpoint left-aligned and the right endpoint right-aligned in their respective colors.
        /// 渲染位于 Banner 下方的 ANSI 24 位真彩色端点色值行，左端靠左对齐、右端靠右对齐并使用对应端点颜色着色。
        /// </summary>
        public static string RenderAnsiColorEndpointsLine(
            BannerGradientPalette palette,
            int lineWidth,
            ConsoleStrings? strings = null,
            string? newLine = null)
        {
            if (lineWidth <= 0)
            {
                return string.Empty;
            }

            (string leftLabel, Rgb leftRgb, int gap, string rightLabel, Rgb rightRgb) =
                BuildColorEndpointsLayout(palette, lineWidth, strings);

            string nl = newLine ?? Environment.NewLine;
            var sb = new StringBuilder(lineWidth + 48);

            if (leftLabel.Length > 0)
            {
                sb.Append("\x1b[38;2;")
                    .Append(leftRgb.R).Append(';')
                    .Append(leftRgb.G).Append(';')
                    .Append(leftRgb.B).Append('m')
                    .Append(leftLabel)
                    .Append("\x1b[0m");
            }

            if (gap > 0)
            {
                sb.Append(' ', gap);
            }

            if (rightLabel.Length > 0)
            {
                sb.Append("\x1b[38;2;")
                    .Append(rightRgb.R).Append(';')
                    .Append(rightRgb.G).Append(';')
                    .Append(rightRgb.B).Append('m')
                    .Append(rightLabel)
                    .Append("\x1b[0m");
            }

            sb.Append(nl);
            return sb.ToString();
        }

        /// <summary>
        /// Renders the plain-text endpoint caption line without any ANSI escape sequences.
        /// 渲染不含任何 ANSI 转义序列的纯文本端点色值行。
        /// </summary>
        public static string RenderPlainColorEndpointsLine(
            BannerGradientPalette palette,
            int lineWidth,
            ConsoleStrings? strings = null,
            string? newLine = null)
        {
            if (lineWidth <= 0)
            {
                return string.Empty;
            }

            (string leftLabel, _, int gap, string rightLabel, _) =
                BuildColorEndpointsLayout(palette, lineWidth, strings);

            string nl = newLine ?? Environment.NewLine;
            var sb = new StringBuilder(lineWidth + 4);
            sb.Append(leftLabel);
            if (gap > 0)
            {
                sb.Append(' ', gap);
            }

            sb.Append(rightLabel).Append(nl);
            return sb.ToString();
        }

        /// <summary>
        /// Renders all banner lines as plain text without any ANSI escape sequences.
        /// 将全部 Banner 行渲染为不含任何 ANSI 转义序列的纯文本。
        /// </summary>
        public static string RenderPlainBanner(
            IReadOnlyList<string> lines,
            int maxColumns = int.MaxValue,
            string? newLine = null)
        {
            ArgumentNullException.ThrowIfNull(lines);

            if (lines.Count == 0 || maxColumns <= 0)
            {
                return string.Empty;
            }

            string nl = newLine ?? Environment.NewLine;
            var sb = new StringBuilder(lines.Count * 84);

            for (int row = 0; row < lines.Count; row++)
            {
                string line = lines[row];
                int len = Math.Min(line.Length, maxColumns);
                sb.Append(line, 0, len).Append(nl);
            }

            return sb.ToString();
        }
    }
}
