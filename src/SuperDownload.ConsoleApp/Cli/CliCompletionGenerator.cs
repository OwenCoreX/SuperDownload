using System;
using System.CommandLine;
using System.IO;
using System.Threading.Tasks;
using SuperDownload.ConsoleApp.Localization;

namespace SuperDownload.ConsoleApp.Cli
{
    /// <summary>
    /// Generates shell auto-completion scripts (PowerShell, Bash, Zsh, Fish) backed by
    /// <c>System.CommandLine</c>'s built-in <c>[suggest]</c> directive.
    /// 生成基于 <c>System.CommandLine</c> 内置 <c>[suggest]</c> 指令的跨平台 Shell 自动补全脚本
    /// （支持 PowerShell、Bash、Zsh 与 Fish）。
    /// </summary>
    internal static class CliCompletionGenerator
    {
        public const string DefaultCommandName = "SuperDownload.ConsoleApp";

        public static Command BuildCompletionCommand(
            ConsoleStrings strings,
            TextWriter output,
            TextWriter error)
        {
            var completionCmd = new Command("completion", strings.CliCompletionDescription);

            var shellArg = new Argument<string>("shell")
            {
                Description = strings.CliCompletionShellArgDescription,
                Arity = ArgumentArity.ExactlyOne
            };
            shellArg.CompletionSources.Add("powershell", "bash", "zsh", "fish");

            var commandOption = new Option<string?>("--command", "-c")
            {
                Description = strings.CliCompletionCommandOptionDescription
            };

            completionCmd.Arguments.Add(shellArg);
            completionCmd.Options.Add(commandOption);

            completionCmd.SetAction((parseResult, _) =>
            {
                string shell = parseResult.GetValue(shellArg) ?? string.Empty;
                string? commandName = parseResult.GetValue(commandOption);
                string effectiveCommand = string.IsNullOrWhiteSpace(commandName)
                    ? DefaultCommandName
                    : commandName.Trim();

                if (!TryGenerateScript(shell, effectiveCommand, out string script))
                {
                    error.WriteLine(strings.CliUnsupportedShellError(shell));
                    return Task.FromResult(AppExitCodes.InvalidInput);
                }

                output.WriteLine(script);
                return Task.FromResult(AppExitCodes.Success);
            });

            return completionCmd;
        }

        internal static bool TryGenerateScript(string? shell, string commandName, out string script)
        {
            script = string.Empty;
            if (string.IsNullOrWhiteSpace(shell))
            {
                return false;
            }

            string normalizedShell = shell.Trim().ToLowerInvariant();
            string safeCommand = string.IsNullOrWhiteSpace(commandName) ? DefaultCommandName : commandName.Trim();

            switch (normalizedShell)
            {
                case "powershell":
                case "pwsh":
                    script = GeneratePowerShellScript(safeCommand);
                    return true;

                case "bash":
                    script = GenerateBashScript(safeCommand);
                    return true;

                case "zsh":
                    script = GenerateZshScript(safeCommand);
                    return true;

                case "fish":
                    script = GenerateFishScript(safeCommand);
                    return true;

                default:
                    return false;
            }
        }

        private static string GeneratePowerShellScript(string commandName)
        {
            string escaped = commandName.Replace("'", "''", StringComparison.Ordinal);
            string exeName = commandName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? commandName
                : commandName + ".exe";
            string escapedExe = exeName.Replace("'", "''", StringComparison.Ordinal);

            return
$@"# SuperDownload PowerShell completion
Register-ArgumentCompleter -Native -CommandName @('{escaped}', '{escapedExe}') -ScriptBlock {{
    param($wordToComplete, $commandAst, $cursorPosition)
    $exe = $commandAst.CommandElements[0].Extent.Text
    $line = $commandAst.ToString()
    $suggestions = & $exe ""[suggest:$cursorPosition]"" ""$line"" 2>$null
    foreach ($item in $suggestions) {{
        if (-not [string]::IsNullOrWhiteSpace($item)) {{
            [System.Management.Automation.CompletionResult]::new($item, $item, 'ParameterValue', $item)
        }}
    }}
}}";
        }

        private static string GenerateBashScript(string commandName)
        {
            string escaped = commandName.Replace("\"", "\\\"", StringComparison.Ordinal);
            return
$@"# SuperDownload Bash completion (compatible with Linux Bash & macOS Bash 3.2+)
_superdownload_completions() {{
    local exe=""${{COMP_WORDS[0]:-{escaped}}}""
    local line=""${{COMP_LINE}}""
    local point=""${{COMP_POINT}}""
    local item
    COMPREPLY=()
    while IFS= read -r item; do
        if [[ -n ""$item"" ]]; then
            COMPREPLY+=(""$item"")
        fi
    done < <(""$exe"" ""[suggest:${{point}}]"" ""${{line}}"" 2>/dev/null)
}}
complete -o default -F _superdownload_completions ""{escaped}""";
        }

        private static string GenerateZshScript(string commandName)
        {
            string escaped = commandName.Replace("\"", "\\\"", StringComparison.Ordinal);
            return
$@"#compdef {commandName}
# SuperDownload Zsh completion
_superdownload_completions() {{
    local -a completions
    local exe=""${{words[1]:-{escaped}}}""
    local line=""${{BUFFER}}""
    local point=""${{CURSOR}}""
    completions=(""${{(@f)$(""$exe"" ""[suggest:${{point}}]"" ""${{line}}"" 2>/dev/null)}}"")
    if [[ ${{#completions[@]}} -gt 0 && -n ""${{completions[1]}}"" ]]; then
        compadd -a completions
    fi
}}
compdef _superdownload_completions ""{escaped}""";
        }

        private static string GenerateFishScript(string commandName)
        {
            string escaped = commandName.Replace("\"", "\\\"", StringComparison.Ordinal);
            return
$@"# SuperDownload Fish completion
function __superdownload_complete
    set -l tokens (commandline -opc)
    set -l exe ""{escaped}""
    if test (count $tokens) -ge 1
        set exe $tokens[1]
    end
    set -l cmd (commandline -cp)
    set -l cursor (commandline -C)
    ""$exe"" ""[suggest:$cursor]"" ""$cmd"" 2>/dev/null
end
complete -c ""{escaped}"" -f -a '(__superdownload_complete)'";
        }
    }
}
