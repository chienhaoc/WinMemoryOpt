using System;
namespace WinMemoryOpt.Core
{
    public static class StartupCommand
    {
        public static string CreateArguments(string executablePath)
        {
            if (string.IsNullOrWhiteSpace(executablePath) || executablePath.IndexOf('"') >= 0)
                throw new ArgumentException("Invalid executable path", nameof(executablePath));
            // The /TR argument itself contains quoted executable path; escaped quotes
            // survive Windows command-line argument parsing as literal characters.
            return "/Create /TN \"WinMemoryOpt_AutoStart\" /TR \"\\\"" + executablePath + "\\\"\" /SC ONLOGON /RL HIGHEST /F";
        }
    }
}
