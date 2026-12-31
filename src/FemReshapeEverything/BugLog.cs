using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using UnityEngine;

namespace FemReshapeEverything
{
    /// <summary>
    /// "Copy log for bug report": the part of BepInEx's LogOutput.log that helps with a Fem Reshape or Complicated
    /// Characters Core problem, copied to the clipboard. CCC's lines are found by their log source names only.
    /// </summary>
    internal static class BugLog
    {
        // The most that is copied; the newest lines are kept when there are more.
        private const int MostChars = 200000;

        // Log sources whose lines are kept, matched in the "[Level:Source]" prefix.
        private static readonly string[] Sources = { "FemReshapeEverything", "ComplicatedCharactersCore", "CCC " };

        /// <summary>The button's click: Debug logging on first if it is off, else the log copied. Returns the message to show.</summary>
        internal static string Click()
        {
            if (!FemLog.On)
            {
                if (FemLog.Debug != null)
                {
                    FemLog.Debug.Value = true;
                }
                return "Debug logging is on now: do what shows the problem, then click Copy log for bug report again";
            }
            try
            {
                string text = Collect(out int lines);
                GUIUtility.systemCopyBuffer = text;
                Plugin.Log.LogInfo($"Copy log for bug report: {lines} lines, {text.Length} characters");
                return $"Copied {lines} log lines ({text.Length / 1024} KB): paste them into the bug report";
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Copy log for bug report: {ex.Message}");
                return "Could not read the log: " + ex.Message;
            }
        }

        internal static string Collect(out int count)
        {
            string path = Path.Combine(BepInEx.Paths.BepInExRootPath, "LogOutput.log");
            string all;
            // BepInEx keeps the file open for writing.
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream))
            {
                all = reader.ReadToEnd();
            }
            var kept = new List<string>();
            bool keeping = false;
            foreach (var raw in all.Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                if (line.StartsWith("["))
                {
                    int end = line.IndexOf(']');
                    string prefix = end > 0 ? line.Substring(0, end) : line;
                    keeping = Sources.Any(s => prefix.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0)
                              || prefix.StartsWith("[Error") || prefix.StartsWith("[Fatal")
                              || line.IndexOf("Exception", StringComparison.Ordinal) >= 0;
                }
                else if (line.IndexOf("Exception", StringComparison.Ordinal) >= 0)
                {
                    keeping = true;
                }
                // A line without a prefix belongs to the line before it (stack traces, long messages).
                if (keeping && line.Length > 0)
                {
                    kept.Add(line);
                }
            }
            var head = new StringBuilder();
            head.AppendLine("Fem Reshape Everything bug report log");
            head.AppendLine("Fem Reshape " + Plugin.PluginVersion + "; " + Versions());
            head.AppendLine($"Unity {Application.unityVersion}; BepInEx {typeof(BepInEx.Paths).Assembly.GetName().Version}; {DateTime.Now:yyyy-MM-dd HH:mm}");
            int room = MostChars - head.Length - 80;
            var body = new List<string>();
            int size = 0;
            for (int i = kept.Count - 1; i >= 0 && size + kept[i].Length + 1 <= room; i--)
            {
                body.Add(kept[i]);
                size += kept[i].Length + 1;
            }
            body.Reverse();
            if (body.Count < kept.Count)
            {
                head.AppendLine($"(the oldest {kept.Count - body.Count} lines left out)");
            }
            head.AppendLine("----");
            count = body.Count;
            return head + string.Join("\n", body);
        }

        /// <summary>The versions of CCC and of Fem's Fika add-on as BepInEx lists them, found by name; "no CCC" without it.</summary>
        private static string Versions()
        {
            var found = IL2CPPChainloader.Instance.Plugins.Values
                .Where(p => p != null && p.Metadata != null && p.Metadata.GUID != Plugin.PluginGuid
                            && (p.Metadata.Name.IndexOf("ComplicatedCharacters", StringComparison.OrdinalIgnoreCase) >= 0
                                || p.Metadata.Name.IndexOf("FemReshape", StringComparison.OrdinalIgnoreCase) >= 0))
                .Select(p => p.Metadata.Name + " " + p.Metadata.Version)
                .ToList();
            if (!found.Any(f => f.IndexOf("ComplicatedCharacters", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                found.Add("no CCC");
            }
            return string.Join("; ", found);
        }
    }
}
