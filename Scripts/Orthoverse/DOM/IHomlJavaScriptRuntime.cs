using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;

namespace Orthoverse.DOM
{
    /// <summary>Receives host-selected entity clicks for delivery on a scheduled script tick.</summary>
    public interface IHomlJavaScriptClickRuntime
    {
        /// <summary>Queues a click. Evaluate canDeliver on the main thread immediately before dispatch.</summary>
        bool TryQueueClick(string entityId, Func<bool> canDeliver);
    }

    /// <summary>A host-provided JavaScript context owned by one HOML document.</summary>
    /// <remarks>Called on the Unity main thread. Implementations should return promptly
    /// and marshal asynchronous results back to that thread before calling host functions.</remarks>
    public interface IHomlJavaScriptRuntime : IDisposable
    {
        void Start(IReadOnlyList<string> scripts, HomlSetPosition setPosition);
        void Tick();
    }

    /// <summary>Requests a new document-local position for the entity identified by ID.</summary>
    public delegate bool HomlSetPosition(string entityId, float x, float y, float z);

    /// <summary>Requests activation or deactivation of a document-local entity subtree.</summary>
    public delegate bool HomlSetVisible(string entityId, bool visible);

    /// <summary>A host operation registered under a name chosen by the host.</summary>
    public delegate UniTask<string> HomlApiOperation(string payload, CancellationToken cancellationToken);

    public delegate UniTask<string> HomlCallApi(string operation, string payload, CancellationToken cancellationToken);

    /// <summary>Optional extension for runtimes that support asynchronous host calls.</summary>
    public interface IHomlJavaScriptApiRuntime : IHomlJavaScriptRuntime
    {
        void Start(IReadOnlyList<string> scripts, HomlSetPosition setPosition, HomlCallApi callApi);
    }

    public interface IHomlJavaScriptSceneRuntime : IHomlJavaScriptApiRuntime
    {
        /// <summary>Starts a runtime with scene operations and an optional API delivery policy.</summary>
        /// <remarks>Evaluate the delivery policy on the Unity main thread immediately before
        /// returning a successful API response to JavaScript. A false result or exception denies delivery.</remarks>
        void Start(IReadOnlyList<string> scripts, HomlSetPosition setPosition,
            HomlCallApi callApi, HomlSetVisible setVisible, Func<string, bool> authorizeApiDelivery = null);
    }
}
