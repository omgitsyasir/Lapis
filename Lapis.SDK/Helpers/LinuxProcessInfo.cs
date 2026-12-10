using System;
using System.Collections.Generic;
using System.IO;

namespace Lapis.SDK.Helpers
{
    /// <summary>
    /// What <c>/proc</c> says about a Linux process that <see cref="System.Diagnostics.Process"/> doesn't:
    /// its state (a zombie has exited, though <see cref="System.Diagnostics.Process.HasExited"/> says it hasn't for
    /// a process that isn't our own child, as <c>kill(pid, 0)</c> still succeeds) and whether it's one of Wine's own
    /// processes rather than part of a game.
    /// </summary>
    internal static class LinuxProcessInfo
    {
        /// <summary>
        /// The processes a Wine prefix runs for itself. They stay up while any other Wine process in the prefix
        /// runs (a pipe relay, another program), so a game that started the prefix must not be held "running" by
        /// them. Matched by name and by running from the prefix's <c>system32</c> or <c>syswow64</c>.
        /// </summary>
        private static readonly HashSet<string> WineSystemPrograms = new(StringComparer.OrdinalIgnoreCase)
        {
            "services.exe",
            "winedevice.exe",
            "plugplay.exe",
            "explorer.exe",
            "rpcss.exe",
            "svchost.exe",
            "tabtip.exe",
            "conhost.exe",
            "winemenubuilder.exe",
            // comm is cut at 15 characters
            "winemenubuilder",
        };

        /// <summary>
        /// Parses <c>/proc/{pid}/stat</c>: <c>pid (comm) state ppid ...</c>, where comm may itself contain spaces
        /// and parentheses (so it runs to the last <c>)</c>).
        /// </summary>
        internal static bool TryParseStat(string stat, out string comm, out char state, out int parentId)
        {
            comm = null;
            state = '\0';
            parentId = 0;

            if (string.IsNullOrEmpty(stat))
                return false;

            var open = stat.IndexOf('(');
            var close = stat.LastIndexOf(')');

            if (open < 0 || close < open || close + 2 >= stat.Length)
                return false;

            comm = stat.Substring(open + 1, close - open - 1);

            var fields = stat.Substring(close + 2).Split(' ');

            if (fields.Length < 2 || fields[0].Length != 1 || !int.TryParse(fields[1], out parentId))
                return false;

            state = fields[0][0];
            return true;
        }

        /// <summary>Zombie (<c>Z</c>) or dead (<c>X</c>/<c>x</c>): exited, whatever <c>kill(pid, 0)</c> says.</summary>
        internal static bool IsDefunctState(char state) => state is 'Z' or 'X' or 'x';

        /// <summary>Whether the process is a zombie or dead. False when its stat can't be read (gone, or not Linux).</summary>
        internal static bool IsDefunct(int processId)
            => TryReadStat(processId, out _, out var state, out _) && IsDefunctState(state);

        /// <param name="comm">The process's name, from its stat.</param>
        /// <param name="commandLine">Its <c>/proc/{pid}/cmdline</c> (arguments separated by NUL).</param>
        internal static bool IsWineSystemProcess(string comm, string commandLine)
        {
            if (string.Equals(comm, "wineserver", StringComparison.Ordinal))
                return true;

            if (string.IsNullOrEmpty(comm) || !WineSystemPrograms.Contains(comm))
                return false;

            var program = (commandLine ?? "").Split('\0')[0].Replace('/', '\\');

            return program.IndexOf(@"\windows\system32\", StringComparison.OrdinalIgnoreCase) >= 0
                || program.IndexOf(@"\windows\syswow64\", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal static bool IsWineSystemProcess(int processId)
        {
            if (!TryReadStat(processId, out var comm, out _, out _))
                return false;

            try
            {
                return IsWineSystemProcess(comm, File.ReadAllText($"/proc/{processId}/cmdline"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        internal static bool TryReadStat(int processId, out string comm, out char state, out int parentId)
        {
            comm = null;
            state = '\0';
            parentId = 0;

            if (!OperatingSystem.IsLinux())
                return false;

            try
            {
                return TryParseStat(File.ReadAllText($"/proc/{processId}/stat"), out comm, out state, out parentId);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }
}
