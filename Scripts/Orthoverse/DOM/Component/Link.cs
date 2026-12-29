using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using System;

using Orthoverse.DOM.Entity;

namespace Orthoverse.DOM.Component
{
    public class Link : ComponentBase
    {
        private static string _name = "link";

        internal string RawHref { get; private set; }
        internal string RawTarget { get; private set; }

        public override void initialize()
        {
            this.name = _name;
        }

        public override ComponentBase newComponent()
        {
            var c = new Link();
            c.initialize();
            return c;
        }

        public override void Parse(string node)
        {
            ParseUtil.parseAttribute(node, ref attrDic);
        }

        public override void Construct(EntityBase e)
        {
            RawHref = attrDic.TryGetValue("href", out var href) ? href : "";
            RawTarget = attrDic.TryGetValue("target", out var target) ? target : null;
            e.SelectionLink = this;
            e.event_start += linkStart;
        }

        public void linkAction() => parent?.OnClickHandler();

        public void linkStart(EntityBase e){
            var c = e.gameObject.GetComponent<Collider>();
            if (c != null)
                c.enabled = true;
            if (e.rootDocument != null && e.rootDocument.dm != null)
                e.rootDocument.dm._postLinkAction?.Invoke(e);
        }
    }

}
