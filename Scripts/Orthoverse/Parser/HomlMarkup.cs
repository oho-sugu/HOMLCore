using System;
using System.Collections.Generic;
using HtmlAgilityPack;

namespace Orthoverse
{
    internal sealed class HomlMarkup
    {
        public IReadOnlyList<HomlElement> Roots { get; }
        public IReadOnlyList<HomlElement> Assets { get; }
        public IReadOnlyList<string> ImageSources { get; }
        public IReadOnlyList<string> LuaScripts { get; }
        public IReadOnlyList<HomlScript> JavaScript { get; }

        private HomlMarkup(List<HomlElement> roots, List<HomlElement> assets, List<string> imageSources,
            List<string> luaScripts, List<HomlScript> javaScript)
        {
            Roots = roots.AsReadOnly();
            Assets = assets.AsReadOnly();
            ImageSources = imageSources.AsReadOnly();
            LuaScripts = luaScripts.AsReadOnly();
            JavaScript = javaScript.AsReadOnly();
        }

        public static HomlMarkup Parse(string source)
        {
            if (source == null)
                throw new ArgumentNullException(nameof(source));

            var html = new HtmlDocument();
            html.LoadHtml(source);
            var assets = new List<HomlElement>();
            var imageSources = new List<string>();
            var luaScripts = new List<string>();
            var javaScript = new List<HomlScript>();
            var roots = ReadElements(html.DocumentNode, assets, imageSources, luaScripts, javaScript);
            return new HomlMarkup(roots, assets, imageSources, luaScripts, javaScript);
        }

        private static List<HomlElement> ReadElements(
            HtmlNode parent, List<HomlElement> assets, List<string> imageSources,
            List<string> luaScripts, List<HomlScript> javaScript)
        {
            var elements = new List<HomlElement>();
            foreach (var node in parent.ChildNodes)
            {
                if (node.NodeType != HtmlNodeType.Element)
                    continue;

                if (node.Name == "a-image" || node.Name == "a-curvedimage")
                {
                    var source = node.GetAttributeValue("src", "").Trim();
                    if (source.Length > 0 && source[0] != '#')
                        imageSources.Add(source);
                }

                if (node.Name == "script")
                {
                    var type = node.GetAttributeValue("type", "").Trim().ToLowerInvariant();
                    var source = node.Attributes["src"]?.Value;
                    if (type == "text/lua" && source == null)
                        luaScripts.Add(node.InnerText);
                    else if (type == "" || type == "text/javascript" || type == "application/javascript")
                        javaScript.Add(source == null
                            ? new HomlScript(node.InnerText, null)
                            : new HomlScript(null, HtmlEntity.DeEntitize(source).Trim()));
                }

                var attributes = new List<KeyValuePair<string, string>>(node.Attributes.Count);
                foreach (var attribute in node.Attributes)
                    attributes.Add(new KeyValuePair<string, string>(attribute.Name, attribute.Value));

                var element = new HomlElement(
                    node.Name,
                    node.Name == "title" ? node.InnerHtml : "",
                    attributes,
                    ReadElements(node, assets, imageSources, luaScripts, javaScript));
                if (parent.Name == "a-assets")
                    assets.Add(element);

                elements.Add(element);
            }

            return elements;
        }
    }

    internal readonly struct HomlScript
    {
        public string Text { get; }
        public string Source { get; }

        public HomlScript(string text, string source)
        {
            Text = text;
            Source = source;
        }
    }

    internal sealed class HomlElement
    {
        public string Name { get; }
        public string Title { get; }
        public IReadOnlyList<KeyValuePair<string, string>> Attributes { get; }
        public IReadOnlyList<HomlElement> Children { get; }

        public HomlElement(string name, string title,
            List<KeyValuePair<string, string>> attributes, List<HomlElement> children)
        {
            Name = name;
            Title = title;
            Attributes = attributes.AsReadOnly();
            Children = children.AsReadOnly();
        }

        public string GetAttribute(string name)
        {
            foreach (var attribute in Attributes)
            {
                if (attribute.Key == name)
                    return attribute.Value;
            }
            return "";
        }
    }
}
