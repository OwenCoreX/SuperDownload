namespace SuperDownload.Core.Strings
{
    public static class FallbackNameStrategies
    {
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

        // 策略 1：标准 GUID (8-4-4-12)
        public static string StandardGuid() => Guid.NewGuid().ToString();

        // 策略 2：没有横杠的 GUID (32个纯十六进制字符)
        public static string DoDashGuid() => Guid.NewGuid().ToString("N");

        // 策略 3：无横杠 GUID 前三段 (8-4-4 拼接)
        public static string ShortGuid()
            => string.Concat(Guid.NewGuid().ToString().Split('-')[..3]);
    }
}