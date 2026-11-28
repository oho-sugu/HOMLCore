using System;
using System.Collections.Generic;
using HtmlAgilityPack;

namespace Orthoverse
{
    internal sealed class HomlMarkup
    {
        public IReadOnlyList<HomlElement> Roots { get; }
        public IReadOnlyList<HomlElement> Assets { get; }
        public IReadOnlyList<string> LuaScripts { get; }

        private HomlMarkup(List<HomlElement> roots, List<HomlElement> assets, List<string> scripts)
        {
            Roots = roots.AsReadOnly();
            Assets = assets.AsReadOnly();
            LuaScripts = scripts.AsReadOnly();
        }

        public static HomlMarkup Parse(string source)
        {
            if (source == null)
                throw new ArgumentNullException(nameof(source));

            var html = new HtmlDocument();
            html.LoadHtml(source);
            var assets = new List<HomlElement>();
            var scripts = new List<string>();
            var roots = ReadElements(html.DocumentNode, assets, scripts);
            return new HomlMarkup(roots, assets, scripts);
        }

        private static List<HomlElement> ReadElements(
            HtmlNode parent, List<HomlElement> assets, List<string> scripts)
        {
            var elements = new List<HomlElement>();
            foreach (var node in parent.ChildNodes)
            {
                if (node.NodeType != HtmlNodeType.Element)
                    continue;

                if (node.Name == "script" && node.GetAttributeValue("type", "") == "text/lua")
                    scripts.Add(node.InnerText);

                var attributes = new List<KeyValuePair<string, string>>(node.Attributes.Count);
                foreach (var attribute in node.Attributes)
                    attributes.Add(new KeyValuePair<string, string>(attribute.Name, attribute.Value));

                var element = new HomlElement(
                    node.Name,
                    node.Name == "title" ? node.InnerHtml : "",
                    attributes,
                    ReadElements(node, assets, scripts));
                if (parent.Name == "a-assets")
                    assets.Add(element);

                elements.Add(element);
            }

            return elements;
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
