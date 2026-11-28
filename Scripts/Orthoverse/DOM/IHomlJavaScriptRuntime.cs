using System;
using System.Collections.Generic;

namespace Orthoverse.DOM
{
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
}
