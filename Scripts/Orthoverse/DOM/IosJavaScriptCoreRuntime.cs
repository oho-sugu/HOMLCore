#if UNITY_IOS && !UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using AOT;

namespace Orthoverse.DOM
{
    /// <summary>Runs trusted scripts synchronously in a standalone iOS JavaScriptCore context.</summary>
    /// <remarks>Scripts share the Unity main thread and must return promptly. This adapter
    /// provides no CPU or memory isolation and should only receive trusted scripts.</remarks>
    public sealed class IosJavaScriptCoreRuntime : IHomlJavaScriptRuntime
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int PositionCallback(IntPtr userData, IntPtr id, float x, float y, float z);

        private static readonly PositionCallback Callback = SetPosition;
        private IntPtr context;
        private GCHandle handle;
        private HomlSetPosition setPosition;
        private Exception callbackError;
        private bool evaluating;
        private bool disposed;

        public void Start(IReadOnlyList<string> scripts, HomlSetPosition setPosition)
        {
            if (disposed || context != IntPtr.Zero)
                throw new InvalidOperationException("The JavaScript context cannot be started.");

            this.setPosition = setPosition ?? throw new ArgumentNullException(nameof(setPosition));
            handle = GCHandle.Alloc(this);
            try
            {
                context = HomlJscCreate(Callback, GCHandle.ToIntPtr(handle));
                if (context == IntPtr.Zero)
                    throw new InvalidOperationException("Could not create a JavaScriptCore context.");

                foreach (var script in scripts)
                {
                    if (disposed)
                        break;
                    Evaluate(script);
                }

                if (!disposed)
                    Evaluate("if (typeof start === 'function') start();");
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Tick()
        {
            if (!disposed && context != IntPtr.Zero)
                Evaluate("if (typeof update === 'function') update();");
        }

        private void Evaluate(string source)
        {
            if (evaluating)
                throw new InvalidOperationException("The JavaScript context is already executing.");

            evaluating = true;
            try
            {
                var error = HomlJscEvaluate(context, source, source.Length);
                if (callbackError != null)
                    throw new InvalidOperationException("A HOML host function failed.", callbackError);
                if (error != IntPtr.Zero)
                    throw new InvalidOperationException(Marshal.PtrToStringUTF8(error));
            }
            finally
            {
                callbackError = null;
                evaluating = false;
                if (disposed)
                    Release();
            }
        }

        [MonoPInvokeCallback(typeof(PositionCallback))]
        private static int SetPosition(IntPtr userData, IntPtr id, float x, float y, float z)
        {
            var runtime = (IosJavaScriptCoreRuntime)GCHandle.FromIntPtr(userData).Target;
            if (runtime.disposed || runtime.callbackError != null)
                return 0;

            try
            {
                return runtime.setPosition(Marshal.PtrToStringUTF8(id), x, y, z) ? 1 : 0;
            }
            catch (Exception error)
            {
                runtime.callbackError = error;
                return 0;
            }
        }

        public void Dispose()
        {
            disposed = true;
            if (!evaluating)
                Release();
        }

        private void Release()
        {
            if (context != IntPtr.Zero)
            {
                HomlJscDestroy(context);
                context = IntPtr.Zero;
            }
            if (handle.IsAllocated)
                handle.Free();
            setPosition = null;
        }

        [DllImport("__Internal", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr HomlJscCreate(PositionCallback callback, IntPtr userData);

        [DllImport("__Internal", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr HomlJscEvaluate(
            IntPtr context, [MarshalAs(UnmanagedType.LPWStr)] string source, int length);

        [DllImport("__Internal", CallingConvention = CallingConvention.Cdecl)]
        private static extern void HomlJscDestroy(IntPtr context);
    }
}
#endif
