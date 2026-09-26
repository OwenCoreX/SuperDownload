namespace SuperDownload.Core.Strings
{
    /// <summary>
    /// Fallback naming modes selected by the user in the settings interface.
    /// 供用户在设置界面选择的兜底文件名生成模式。
    /// </summary>
    public enum FallbackNameMode
    {
        /// <summary>
        /// 20-character short GUID (Default).
        /// 20位短 GUID (默认)。
        /// </summary>
        ShortGuid,

        /// <summary>
        /// 32-character GUID without dashes.
        /// 32位无横杠 GUID。
        /// </summary>
        NoDashGuid,

        /// <summary>
        /// Standard GUID with dashes.
        /// 标准 GUID (带横杠)。
        /// </summary>
        StandardGuid,

        /// <summary>
        /// Custom fixed file name.
        /// 自定义固定文件名。
        /// </summary>
        Custom
    }

    /// <summary>
    /// Strategies for generating fallback file names when the actual file name cannot be determined.
    /// 当无法确定实际文件名时，用于生成兜底文件名的策略类。
    /// </summary>
    public static class FallbackNameStrategies
    {
        /// <summary>
        /// Generic extension appended to fallback file names for unknown file types.
        /// 兜底文件名的通用未知类型扩展名。
        /// </summary>
        public const string UnknownFileTypeExtension = ".superdownload.unknown-filetype";

        /// <summary>
        /// Gets or sets the currently active fallback name mode configured in settings.
        /// 获取或设置设置中当前选中的兜底文件名生成模式。
        /// </summary>
        public static FallbackNameMode CurrentMode { get; set; } = FallbackNameMode.ShortGuid;

        /// <summary>
        /// Gets or sets the custom file name template when Custom mode is selected.
        /// 获取或设置当选择 Custom 模式时的自定义文件名模板（默认不含未知类型扩展名，逻辑中会自动追加）。
        /// </summary>
        public static string CustomName { get; set; } = "download";

        /// <summary>
        /// Strategy router: Returns the corresponding Func&lt;string&gt; delegate based on the configured CurrentMode.
        /// 策略路由：根据设置里的 CurrentMode 自动返回对应的 Func&lt;string&gt; 委托。
        /// </summary>
        public static Func<string> Default => CurrentMode switch
        {
            FallbackNameMode.NoDashGuid => NoDashGuid,
            FallbackNameMode.StandardGuid => StandardGuid,
            FallbackNameMode.Custom => CustomString(CustomName),
            FallbackNameMode.ShortGuid or _ => ShortGuid
        };

        /// <summary>
        /// Higher-Order Function that accepts a custom name and returns a delegate that produces the name with the unknown file type extension appended.
        /// 接受自定义名称并返回可追加未知类型扩展名的高阶函数(Higher-Order Function)。
        /// </summary>
        /// <param name="customName">
        /// The custom base name provided by the user or configuration.
        /// 用户或配置提供的自定义基础名称。
        /// </param>
        /// <returns>
        /// A function that returns the formatted file name string.
        /// 返回格式化后文件名字符串的函数。
        /// </returns>
        public static Func<string> CustomString(string customName) => () =>
            (string.IsNullOrWhiteSpace(customName) ? "download" : customName) + UnknownFileTypeExtension;

        /// <summary>
        /// Generates a fallback file name using a standard GUID format with hyphens.
        /// 使用带横杠的标准 GUID 格式生成兜底文件名。
        /// </summary>
        public static string StandardGuid() =>
            $"{Guid.NewGuid()}{UnknownFileTypeExtension}";

        /// <summary>
        /// Generates a fallback file name using a 32-character GUID without hyphens.
        /// 使用 32 位无横杠 GUID 格式生成兜底文件名。
        /// </summary>
        public static string NoDashGuid() =>
            $"{Guid.NewGuid():N}{UnknownFileTypeExtension}";

        /// <summary>
        /// Generates a fallback file name using a truncated 20-character GUID.
        /// 使用截取的 20 位短 GUID 格式生成兜底文件名。
        /// </summary>
        public static string ShortGuid() =>
            $"{Guid.NewGuid().ToString("N")[..20]}{UnknownFileTypeExtension}";
    }
}