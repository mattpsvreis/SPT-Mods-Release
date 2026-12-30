using System;
using System.Reflection;
using EFT;
using EFT.UI;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace ComplicatedCharactersCore
{
    internal sealed class CccMethodPatch : ModulePatch
    {
        private readonly MethodBase _method;
        private readonly bool _prefix;
        private readonly Action<object> _body;

        public CccMethodPatch(MethodBase method, Action<object> body, bool prefix = false)
        {
            _method = method;
            _body = body;
            _prefix = prefix;
        }

        protected override MethodBase GetTargetMethod() => _method;

        [PatchPrefix]
        public static bool Prefix(object __instance, MethodBase __originalMethod)
        {
            return Run(__originalMethod, __instance, true);
        }

        [PatchPostfix]
        public static void Postfix(object __instance, MethodBase __originalMethod)
        {
            Run(__originalMethod, __instance, false);
        }

        private static readonly System.Collections.Generic.Dictionary<MethodBase, CccMethodPatch> Known =
            new System.Collections.Generic.Dictionary<MethodBase, CccMethodPatch>();

        public new void Enable()
        {
            Known[_method] = this;
            base.Enable();
        }

        private static bool Run(MethodBase method, object instance, bool prefix)
        {
            if (method == null || !Known.TryGetValue(method, out var patch) || patch._prefix != prefix) return true;
            try { patch._body(instance); }
            catch (Exception e) { CccPlugin.Log?.LogError("patch " + method.Name + ": " + e); }
            return true;
        }
    }

    internal static class CccPatches
    {
        public static void Postfix(MethodBase method, Action<object> body) => new CccMethodPatch(method, body).Enable();
        public static void Prefix(MethodBase method, Action<object> body) => new CccMethodPatch(method, body, true).Enable();
    }

    internal sealed class BodiesInitPatch : ModulePatch
    {
        private readonly MethodBase _method;
        public BodiesInitPatch(MethodBase method) { _method = method; }
        protected override MethodBase GetTargetMethod() => _method;

        [PatchPostfix]
        public static void Postfix(PlayerBody __instance) => Bodies.AddFromPatch(__instance);
    }

    internal sealed class PreviewShowPatch : ModulePatch
    {
        private readonly MethodBase _method;
        public PreviewShowPatch(MethodBase method) { _method = method; }
        protected override MethodBase GetTargetMethod() => _method;

        [PatchPrefix]
        public static void Prefix(PlayerModelView __instance) => RetargetProto.PreviewShown.OnShow(__instance);
    }

    internal sealed class HideoutInitPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(typeof(HideoutPlayerOwner), "Init");

        [PatchPostfix]
        public static void Postfix(HideoutPlayerOwner __instance) => RetargetProto.PreviewShown.OnHideout(__instance);
    }

    internal sealed class QuitPatch : ModulePatch
    {
        private readonly MethodBase _method;
        public QuitPatch(MethodBase method) { _method = method; }
        protected override MethodBase GetTargetMethod() => _method;

        [PatchPrefix]
        public static bool Prefix() => HeadTracking.TestControl.AllowQuit();
    }
}
