namespace SuperDownload.Core.Strings
{
    /// <summary>
    /// 供用户在设置界面选择的兜底文件名生成模式(Fallback Naming Modes)
    /// </summary>
    public enum FallbackNameMode
    {
        ShortGuid,      // 20位短 GUID (默认)
        DoDashGuid,     // 32位无横杠 GUID
        StandardGuid,   // 标准 GUID (带横杠)
        Custom          // 自定义固定文件名
    }
    
    public static class FallbackNameStrategies
    {
        // 允许配置当前选中的模式
        public static FallbackNameMode CurrentMode { get; set; } = FallbackNameMode.ShortGuid;
        
        // 如果选择 Custom 模式时的自定义文件名
        public static string CustomName { get; set; } = "download.bin";

        /// <summary>
        /// 策略路由：根据设置里的 CurrentMode 自动返回对应的 Func<string> 委托
        /// </summary>
        public static Func<string> Default => CurrentMode switch
        {
            FallbackNameMode.DoDashGuid => DoDashGuid,
            FallbackNameMode.StandardGuid => StandardGuid,
            FallbackNameMode.Custom => CustomString(CustomName),
            FallbackNameMode.ShortGuid or _ => ShortGuid
        };
        
        // This code utilizes C#'s expression-bodied member syntax and closures;
        // It is essentially a higher-order function that takes a string as input
        // and returns a delegate (or function) capable of producing that string.
        // 这段代码利用了 C# 的表达式主体语法（Expression-bodied members）和闭包（Closure），
        // 本质上是一个高阶函数（Higher-Order Function）：
        // 它的输入是一个字符串，返回值是一个“能产生该字符串的委托（函数）”。

        // Traditional expanded natation
        // 传统展开写法
        // public static Func<string> CustomString(string customName)
        // {
        //     // Returns an anonymous function matching the Func<string> signature
        //     // 返回一个符合 Func<string> 签名的匿名函数
        //     return delegate() 
        //     {
        //         return customName;
        //     };
        // }

        // This method accepts a string "customName" and returns a "Func<string>:, supports closures.
        // 此方法接受一个字符串 customName，返回一个Func<string>，支持闭包。
        public static Func<string> CustomString(string customName) => () => customName;
        public static string StandardGuid() => Guid.NewGuid().ToString();
        public static string DoDashGuid() => Guid.NewGuid().ToString("N");
        public static string ShortGuid() => Guid.NewGuid().ToString("N")[..20];
    }
}