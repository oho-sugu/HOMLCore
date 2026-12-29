using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using Orthoverse.DOM;

namespace Orthoverse
{
    public enum LinkOutcome { Handled, Denied, Cancelled, Failed, UseDefault }
    public enum LinkPolicy { Standalone, HostRequired }
    public enum JavaScriptFaultKind { Start, Update }

    public interface IHomlNavigationHandler
    {
        UniTask<LinkOutcome> NavigateAsync(HomlLinkRequest request, CancellationToken sourceLifetime);
    }

    public sealed class HomlLinkRequest
    {
        internal HomlLinkRequest(Document source, string entityId, string href, string target)
        {
            SourceDocument = source;
            SourceEntityId = entityId;
            BaseUri = source.uri;
            RawHref = href;
            RawTarget = target;
            RequestId = Guid.NewGuid().ToString("N");
        }

        public Document SourceDocument { get; }
        public string SourceEntityId { get; }
        public Uri BaseUri { get; }
        public string RawHref { get; }
        /// <summary>Null when the target attribute is omitted.</summary>
        public string RawTarget { get; }
        public string RequestId { get; }
    }
}
