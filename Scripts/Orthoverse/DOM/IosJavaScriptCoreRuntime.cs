#if UNITY_IOS && !UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using static Orthoverse.DOM.HomlJavaScriptMessages;

namespace Orthoverse.DOM
{
    /// <summary>Runs trusted scripts synchronously in a standalone iOS JavaScriptCore context.</summary>
    /// <remarks>Scripts share the Unity main thread and must return promptly. This adapter
    /// provides no CPU or memory isolation and should only receive trusted scripts.</remarks>
    public sealed class IosJavaScriptCoreRuntime : IHomlJavaScriptSceneRuntime, IHomlJavaScriptClickRuntime
    {
        private IntPtr context;
        private HomlJavaScriptMessages messages;
        private bool disposed;

        private IosJavaScriptCoreRuntime() { }

        /// <summary>Creates a runtime for scripts whose complete source the host trusts.</summary>
        /// <remarks>The host must establish trust for every script, including external sources,
        /// before attaching this runtime. JavaScript can block the Unity main thread.</remarks>
        public static IosJavaScriptCoreRuntime CreateForTrustedScripts() => new IosJavaScriptCoreRuntime();

        public void Start(IReadOnlyList<string> scripts, HomlSetPosition setPosition) =>
            Start(scripts, setPosition, null);

        public void Start(IReadOnlyList<string> scripts, HomlSetPosition setPosition, HomlCallApi callApi) =>
            Start(scripts, setPosition, callApi, null);

        public void Start(IReadOnlyList<string> scripts, HomlSetPosition setPosition,
            HomlCallApi callApi, HomlSetVisible setVisible, Func<string, bool> authorizeApiDelivery = null)
        {
            if (disposed || context != IntPtr.Zero)
                throw new InvalidOperationException("The JavaScript context cannot be started.");

            try
            {
                messages = new HomlJavaScriptMessages(setPosition, callApi, setVisible, authorizeApiDelivery);
                context = HomlJscCreate();
                if (context == IntPtr.Zero)
                    throw new InvalidOperationException("Could not create a JavaScriptCore context.");

                Evaluate(Bootstrap);
                foreach (var script in scripts)
                    Evaluate(script);

                messages.ApplyReply(Evaluate(RunStart, readReply: true));
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public bool TryQueueClick(string entityId, Func<bool> canDeliver) => messages?.TryQueueClick(entityId, canDeliver) == true;

        public void Tick()
        {
            if (disposed || context == IntPtr.Zero)
                return;

            var completion = messages.TakeCompletion();
            if (disposed)
                return;
            if (completion != null)
                Evaluate(completion);
            else
            {
                var update = messages.TakeUpdate();
                if (!disposed)
                    messages.ApplyReply(Evaluate(update, readReply: true));
            }
        }

        private string Evaluate(string source, bool readReply = false)
        {
            var error = HomlJscEvaluate(context, source, source.Length,
                readReply ? MaxReplySize : 0, out var result);
            if (error != IntPtr.Zero)
                throw new InvalidOperationException(Marshal.PtrToStringUTF8(error));
            return result == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(result);
        }

        public void Dispose()
        {
            if (disposed)
                return;

            disposed = true;
            try
            {
                messages?.Dispose();
            }
            finally
            {
                messages = null;
                if (context != IntPtr.Zero)
                {
                    HomlJscDestroy(context);
                    context = IntPtr.Zero;
                }
            }
        }

        [DllImport("__Internal", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr HomlJscCreate();

        [DllImport("__Internal", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr HomlJscEvaluate(IntPtr context,
            [MarshalAs(UnmanagedType.LPWStr)] string source, int length, int resultLimit, out IntPtr result);

        [DllImport("__Internal", CallingConvention = CallingConvention.Cdecl)]
        private static extern void HomlJscDestroy(IntPtr context);
    }
}
#endif
