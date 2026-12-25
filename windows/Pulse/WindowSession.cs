using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Automation;

namespace Pulse
{
    // Resolve the *visible* thread. LastWriteTime and “running” can both point
    // to a background conversation. They are never selectors in window mode.
    internal static class WindowSession
    {
        static readonly Regex LocalRoute = new Regex(
            @"^(?:[a-zA-Z][a-zA-Z0-9+.-]*://[^/#?]*/*#?)?/local/([0-9a-fA-F-]{36})/?(?:[?#].*)?$",
            RegexOptions.CultureInvariant);

        internal static string ThreadId(string route)
        {
            if (String.IsNullOrWhiteSpace(route)) return null;
            var match = LocalRoute.Match(route.Trim().Trim('"'));
            Guid id;
            return match.Success && Guid.TryParseExact(match.Groups[1].Value, "D", out id)
                ? id.ToString("D") : null;
        }

        static string Clean(string title)
        {
            return String.IsNullOrEmpty(title) ? "" : Regex.Replace(title.Trim(), @"\s+", " ");
        }

        // A route from the desktop preferences belongs to the application, not
        // necessarily the active HWND. Never consult it to break multi-window ties.
        internal static string Match(string title, string documentRoute, string desktopId,
            bool onlyWindow, IDictionary<string, string> names)
        {
            var explicitId = ThreadId(documentRoute);
            if (explicitId != null) return explicitId;
            if (!String.IsNullOrEmpty(documentRoute) && (documentRoute.StartsWith("/new",StringComparison.OrdinalIgnoreCase)
                || documentRoute.StartsWith("/settings",StringComparison.OrdinalIgnoreCase))) return null;
            var caption = Clean(title);
            if (caption.Length > 0)
            {
                var candidates = names.Where(p => p.Value == caption).Select(p => p.Key).ToArray();
                if (candidates.Length == 1) return candidates[0];
                if (candidates.Length > 1)
                    return onlyWindow && candidates.Contains(desktopId) ? desktopId : null;
                // Don't carry over an unrelated route when a new chat, settings,
                // or an unindexed tab replaces the previous document.
                if (!String.Equals(caption, "ChatGPT", StringComparison.OrdinalIgnoreCase) &&
                    !String.Equals(caption, "Codex", StringComparison.OrdinalIgnoreCase)) return null;
            }
            return onlyWindow ? desktopId : null;
        }

        delegate bool Visitor(IntPtr window, IntPtr state);
        [DllImport("user32.dll")] static extern bool EnumWindows(Visitor visitor, IntPtr state);

        static bool SingleHost(IntPtr host)
        {
            bool another = false;
            bool enumerated = EnumWindows(delegate(IntPtr other, IntPtr state)
            {
                if (other != host && Host.Matches(other)) { another = true; return false; }
                return true;
            }, IntPtr.Zero);
            return enumerated && !another;
        }

        internal static string Resolve(IntPtr host, string home, IDictionary<string, string> names)
        {
            if (host == IntPtr.Zero || !Host.Matches(host)) return null;
            string title = null, url = null;
            try
            {
                // Electron's Win32 caption may be just “ChatGPT”. The accessible
                // top-level document has the actual thread name, even when idle.
                // Query only this document, never enumerate chats or message text.
                var window = AutomationElement.FromHandle(host);
                var condition = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document);
                var doc = window.FindFirst(TreeScope.Descendants, condition);
                if (doc != null)
                {
                    title = doc.Current.Name;
                    url = doc.GetCurrentPropertyValue(ValuePattern.ValueProperty, true) as string;
                }
                else title = window.Current.Name;
            }
            catch (ElementNotAvailableException) { return null; }
            catch (COMException) { }
            catch (InvalidOperationException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { return null; }
            var match = Match(title, url, null, false, names);
            if (match != null) return match;
            if (!SingleHost(host)) return null;
            return Match(title, url, DesktopId(home), true, names);
        }

        // Read-only, using the SQLite runtime included in Windows 10+. Do not
        // copy a live database or open it with immutable=1: that loses WAL updates.
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int sqlite3_open_v2(byte[] file, out IntPtr db, int options, IntPtr vfs);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int sqlite3_prepare16_v2(IntPtr db, string query, int length, out IntPtr statement, IntPtr tail);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int sqlite3_step(IntPtr statement);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr sqlite3_column_text16(IntPtr statement, int column);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int sqlite3_finalize(IntPtr statement);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int sqlite3_close(IntPtr db);

        internal static string DesktopId(string home)
        {
            string database = Path.Combine(home, ".codex-global-state.sqlite");
            if (!File.Exists(database)) return null;
            IntPtr db = IntPtr.Zero, statement = IntPtr.Zero;
            try
            {
                if (sqlite3_open_v2(Encoding.UTF8.GetBytes(database + "\0"), out db, 1, IntPtr.Zero) != 0)
                    return null;
                // If profiles disagree, a global route alone is not sufficient.
                const string query = "SELECT DISTINCT value FROM settings WHERE key='desktop-last-route-v1' LIMIT 2";
                if (sqlite3_prepare16_v2(db, query, -1, out statement, IntPtr.Zero) != 0 || sqlite3_step(statement) != 100)
                    return null;
                var route = Marshal.PtrToStringUni(sqlite3_column_text16(statement, 0));
                return sqlite3_step(statement) == 101 ? ThreadId(route) : null;
            }
            catch (DllNotFoundException) { return null; }
            catch (EntryPointNotFoundException) { return null; }
            catch (BadImageFormatException) { return null; }
            finally
            {
                if (statement != IntPtr.Zero) sqlite3_finalize(statement);
                if (db != IntPtr.Zero) sqlite3_close(db);
            }
        }
    }
}
