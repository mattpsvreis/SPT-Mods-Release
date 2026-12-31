using System;
using System.Collections.Generic;
using EFT.UI;
using Il2CppInterop.Runtime.Injection;
using Il2CppInterop.Runtime.InteropTypes;

namespace FemReshapeEverything
{
    /// <summary>
    /// Tab.Init only accepts an IL2CPP object. The Reshape page and its section tabs stay managed,
    /// and this controller is the object the Character screen calls.
    /// </summary>
    internal sealed class Il2CppTabController : Il2CppSystem.Object, ITabController
    {
        // IL2CPP can rebuild the managed wrapper from the native pointer. The callbacks live here
        // so a rebuilt wrapper still finds the page it belongs to.
        static readonly Dictionary<IntPtr, Il2CppTabController> Kept = new Dictionary<IntPtr, Il2CppTabController>();

        readonly Action _show;
        readonly Func<System.Threading.Tasks.Task<bool>> _hide;

        public Il2CppTabController(IntPtr pointer) : base(pointer) { }

        Il2CppTabController(Action show, Func<System.Threading.Tasks.Task<bool>> hide)
            : base(ClassInjector.DerivedConstructorPointer<Il2CppTabController>())
        {
            ClassInjector.DerivedConstructorBody(this);
            _show = show;
            _hide = hide;
            Kept[Pointer] = this;
        }

        internal static ITabController Bind(Action show, Func<System.Threading.Tasks.Task<bool>> hide)
        {
            return new Il2CppTabController(show, hide);
        }

        internal static void Release(ITabController controller)
        {
            if (controller != null)
            {
                Kept.Remove(controller.Pointer);
            }
        }

        Il2CppTabController Live()
        {
            return Kept.TryGetValue(Pointer, out var live) ? live : this;
        }

        public void Show()
        {
            Live()._show?.Invoke();
        }

        public Il2CppSystem.Threading.Tasks.Task<bool> TryHide()
        {
            var hide = Live()._hide;
            var task = hide != null ? hide() : System.Threading.Tasks.Task.FromResult(true);
            return task.ToIl2Cpp();
        }
    }
}
