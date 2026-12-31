using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BepInEx.Unity.IL2CPP;
using Mono.Cecil;
using UnityEngine;

namespace FemReshapeEverything
{
    /// <summary>
    /// Loads the Fika add-on (FemReshapeEverything.Fika.dll, next to this plugin) only while Fika is running. The add-on's
    /// types are built on Fika's, and the game scans the types of every loaded assembly at start: with Fika missing, a
    /// loaded add-on would make that scan fail and break the game. So it stays unloaded unless Fika is there and has every
    /// type the add-on uses.
    /// </summary>
    internal static class FikaAddon
    {
        internal const string FikaGuid = "com.fika.core";
        internal const string FileName = "FemReshapeEverything.Fika.dll";
        private const string FikaAssembly = "Fika.Core";
        private const string EntryType = "FemReshapeEverything.Fika.Entry";

        internal static void TryLoad(GameObject host)
        {
            string path = Path.Combine(Path.GetDirectoryName(typeof(FikaAddon).Assembly.Location), FileName);
            bool fika = IL2CPPChainloader.Instance.Plugins.ContainsKey(FikaGuid);
            if (!fika)
            {
                Plugin.Log.LogInfo("Fika is not running: shapes are not shared");
                return;
            }
            if (!File.Exists(path))
            {
                Plugin.Log.LogInfo($"Fika is running but {FileName} is not installed: shapes are not shared");
                return;
            }
            try
            {
                Assembly fikaCore = FindLoaded(FikaAssembly);
                if (fikaCore == null)
                {
                    Plugin.Log.LogWarning($"Fika is running but {FikaAssembly} is not loaded: shapes are not shared");
                    return;
                }
                List<string> missing = MissingTypes(path, fikaCore);
                if (missing.Count > 0)
                {
                    Plugin.Log.LogError($"{FileName} does not fit this Fika version ({fikaCore.GetName().Version}), shapes are not " +
                                        $"shared. Missing: {string.Join(", ", missing)}");
                    return;
                }
                Type entry = Assembly.LoadFrom(path).GetType(EntryType, true);
                entry.GetMethod("Init", BindingFlags.Public | BindingFlags.Static).Invoke(null, new object[] { host });
                Plugin.Log.LogInfo("Sharing body shapes with Fika players");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Could not hook into Fika (a different Fika version?): {ex}");
            }
        }

        /// <summary>The types the add-on takes from Fika.Core that this Fika.Core does not have. Reads the add-on without loading it.</summary>
        internal static List<string> MissingTypes(string addonPath, Assembly fikaCore)
        {
            var missing = new List<string>();
            string fikaName = fikaCore.GetName().Name;
            using (var module = ModuleDefinition.ReadModule(addonPath))
            {
                foreach (TypeReference type in module.GetTypeReferences())
                {
                    if (type.Scope is AssemblyNameReference scope && scope.Name == fikaName)
                    {
                        string name = ReflectionName(type);
                        if (fikaCore.GetType(name, false) == null)
                        {
                            missing.Add(name);
                        }
                    }
                }
            }
            return missing;
        }

        private static string ReflectionName(TypeReference type)
        {
            return type.DeclaringType != null ? ReflectionName(type.DeclaringType) + "+" + type.Name : type.FullName;
        }

        private static Assembly FindLoaded(string name)
        {
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly.GetName().Name == name)
                {
                    return assembly;
                }
            }
            return null;
        }
    }
}
