using System;
using Orthoverse.DOM.Entity;
using UnityEngine;
using UnityEngine.Rendering;

namespace Orthoverse.DOM.Component
{
    public class Material : ComponentBase
    {
        public UnityEngine.Material material;
        internal string DefaultShader { get; set; } = "standard";

        public override void initialize() => name = "material";

        public override ComponentBase newComponent()
        {
            var component = new Material();
            component.initialize();
            return component;
        }

        public override void Parse(string value) => ParseUtil.parseAttribute(value, ref attrDic);

        public override void Construct(EntityBase entity)
        {
            var shaderName = attrDic.TryGetValue("shader", out var requestedShader) ? requestedShader : DefaultShader;
            var renderer = entity.gameObject.AddComponent<MeshRenderer>();
            if (shaderName != "standard" && shaderName != "flat")
                return;

            var document = entity.rootDocument;
            Texture2D texture = null;
            if (attrDic.TryGetValue("src", out var source))
            {
                source = source.Trim();
                if (!document.textures.TryGetValue(source.TrimStart('#'), out texture) &&
                    !source.StartsWith("#", StringComparison.Ordinal) &&
                    Uri.TryCreate(document.uri, source, out var uri))
                    document.TexturesByUri.TryGetValue(uri.AbsoluteUri, out texture);
            }

            var flat = shaderName == "flat";
            var template = flat ? document.FlatMaterialTemplate : document.StandardMaterialTemplate;
            material = template != null
                ? new UnityEngine.Material(template)
                : new UnityEngine.Material(FindDefaultShader(flat, texture != null));
            document.OwnRenderAsset(material);

            if (attrDic.TryGetValue("color", out var code) || template == null)
            {
                var color = code == null ? Color.white : ParseUtil.parseColor(code);
                if (material.HasProperty("_BaseColor"))
                    material.SetColor("_BaseColor", color);
                else if (material.HasProperty("_Color"))
                    material.SetColor("_Color", color);
            }

            if (texture != null)
            {
                if (material.HasProperty("_BaseMap"))
                    material.SetTexture("_BaseMap", texture);
                else if (material.HasProperty("_MainTex"))
                    material.SetTexture("_MainTex", texture);
            }

            renderer.sharedMaterial = material;
        }

        private static Shader FindDefaultShader(bool flat, bool textured)
        {
            string name;
            if (GraphicsSettings.currentRenderPipeline != null)
                name = flat ? "Universal Render Pipeline/Unlit" : "Universal Render Pipeline/Lit";
            else if (flat)
                name = textured ? "Unlit/Texture" : "Unlit/Color";
            else
                name = "Standard";

            var shader = Shader.Find(name);
            if (shader == null)
                throw new InvalidOperationException($"Shader '{name}' is unavailable. Assign a HOML material template.");

            return shader;
        }
    }
}
