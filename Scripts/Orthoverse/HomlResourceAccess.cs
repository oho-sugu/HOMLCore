using System;
using System.Text;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace Orthoverse
{
    public enum HomlResourceKind
    {
        Markup,
        Texture,
        Asset,
        Model,
        ModelDependency,
        JavaScript
    }

    /// <summary>Supplies resource bytes or throws to reject a request. A rejection never falls back to the network.</summary>
    public delegate UniTask<byte[]> HomlResourceProvider(
        Uri documentUri, Uri resourceUri, HomlResourceKind kind, CancellationToken cancellationToken);

    internal sealed class HomlResourceAccess
    {
        private readonly Uri documentUri;
        private readonly HomlResourceProvider provider;

        internal HomlResourceAccess(Uri documentUri, HomlResourceProvider provider)
        {
            this.documentUri = documentUri;
            this.provider = provider;
        }

        internal async UniTask<string> ReadMarkup(CancellationToken token)
        {
            if (provider != null)
            {
                var bytes = await ReadBytes(documentUri, HomlResourceKind.Markup, token);
                return Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
            }

            using var request = UnityWebRequest.Get(documentUri);
            request.timeout = 30;
            await request.SendWebRequest().WithCancellation(token);
            return request.downloadHandler.text;
        }

        internal async UniTask<string> ReadJavaScript(Uri uri, CancellationToken token)
        {
            if (provider == null)
                throw new UnauthorizedAccessException("External JavaScript requires a HOML resource provider.");

            var bytes = await ReadBytes(uri, HomlResourceKind.JavaScript, token);
            return Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
        }

        internal async UniTask<byte[]> ReadBytes(Uri uri, HomlResourceKind kind, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (provider != null)
            {
                byte[] bytes;
                try
                {
                    bytes = await provider(documentUri, uri, kind, token).AttachExternalCancellation(token);
                }
                finally
                {
                    await UniTask.SwitchToMainThread();
                }
                token.ThrowIfCancellationRequested();
                return bytes ?? throw new InvalidOperationException("The HOML resource provider returned no data.");
            }

            using var request = UnityWebRequest.Get(uri);
            request.timeout = 30;
            await request.SendWebRequest().WithCancellation(token);
            return request.downloadHandler.data;
        }

        internal async UniTask<Texture2D> ReadTexture(Uri uri, CancellationToken token)
        {
            if (provider == null)
            {
                using var request = UnityWebRequestTexture.GetTexture(uri, nonReadable: true);
                request.timeout = 30;
                await request.SendWebRequest().WithCancellation(token);
                return DownloadHandlerTexture.GetContent(request);
            }

            var bytes = await ReadBytes(uri, HomlResourceKind.Texture, token);
            var texture = new Texture2D(2, 2);
            try
            {
                if (!ImageConversion.LoadImage(texture, bytes, markNonReadable: true))
                    throw new FormatException("The HOML texture could not be decoded.");
                return texture;
            }
            catch
            {
                if (Application.isPlaying)
                    UnityEngine.Object.Destroy(texture);
                else
                    UnityEngine.Object.DestroyImmediate(texture);
                throw;
            }
        }
    }
}
