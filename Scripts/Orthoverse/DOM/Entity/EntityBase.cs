using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using System.Text.RegularExpressions;

using MoonSharp.Interpreter;

using Orthoverse.DOM.Entity;
using Orthoverse.DOM.Component;

namespace Orthoverse.DOM.Entity
{
    public delegate void OnClick();
    public delegate void OnOver();
    public delegate void OnOut();
    public delegate void OnStart(EntityBase e);

    [MoonSharpUserData]
    public class EntityBase : MonoBehaviour
    {
        protected Dictionary<string,ComponentAttribute> attrAlias;
        protected Dictionary<string,ComponentBase> components = new Dictionary<string, ComponentBase>();
        protected List<EntityBase> children = new List<EntityBase>();

        public Document rootDocument;
        internal string DocumentId { get; set; }
        internal Link SelectionLink { get; set; }

        public OnClick event_click;
        public OnOver event_over;
        public OnOut event_out;
        public OnStart event_start;

        public void ParseAttributes(IReadOnlyList<KeyValuePair<string, string>> attributes){
            foreach(var attr in attributes){
                if(attrAlias.ContainsKey(attr.Key)){
                    if(components.ContainsKey(attrAlias[attr.Key].component)){
                        components[attrAlias[attr.Key].component].addAttribute(attrAlias[attr.Key].property, attr.Value);
                    } else {
                        var c = ComponentTemplate.getComponent(attrAlias[attr.Key].component);
                        if(c != null){
                            c.addAttribute(attrAlias[attr.Key].property, attr.Value);
                            components.Add(c.getName(), c);
                        }
                    }
                } else {
                    if(components.ContainsKey(attr.Key)){
                        components[attr.Key].Parse(attr.Value);
                    } else {
                        string attrName;
                        if(attr.Key.Contains("__")){
                            int locUS = attr.Key.IndexOf("__");
                            attrName = attr.Key.Substring(0,locUS);
                        } else {
                            attrName = attr.Key;
                        }
                        var c = ComponentTemplate.getComponent(attrName);
                        if(c != null){
                            c.Parse(attr.Value);
                            components.Add(attr.Key, c);
                        } else {
                            //Debug.Log(attr.Key + " Not found. Do you register Component Factory?");
                        }
                    }
                }
            }
        }

        public ComponentBase GetComponentBase(string name){
            ComponentBase v;
            v = components.TryGetValue(name, out v) ? v : null;
            return v;
        }

        protected void addComponentMapping(string componentName, string property){
            var attrName = Regex.Replace(property, "([a-z])([A-Z])", "$1-$2").ToLowerInvariant();
            if(attrAlias.ContainsKey(attrName)){
                attrName = componentName + "-" + attrName;
            }
            attrAlias.Add(attrName, new ComponentAttribute(componentName,property));
        }

        // Initialize exec only once from EntityFactory
        public virtual void initialize(){
            return;
        }

        // Construct Entity
        // - Construct Unity Game Object
        // - Construct Component and link to GameObject
        public void Construct(Document d){
            this.rootDocument = d;
            foreach(var c in components.Values){
                c.AddParent(this);
                c.Construct(this);
            }
            this.Construct();
            return;
        }

        public virtual void Construct(){
            return;
        }

        

        void Start(){
            event_start?.Invoke(this);
            event_start = null;

            foreach(ComponentBase c in components.Values){
                c.start();
            }
        }
        public void addChild(EntityBase child){
            children.Add(child);
        }

        public void OnClickHandler() => Select();

        internal bool Select()
        {
            if (!isActiveAndEnabled)
                return true;
            if (SelectionLink != null && rootDocument != null && rootDocument.dm != null)
            {
                var manager = rootDocument.dm;
                var consumed = manager.NavigationPolicy != LinkPolicy.Standalone;
                manager.SelectLink(this, SelectionLink.RawHref, SelectionLink.RawTarget);
                if (consumed)
                    return true;
            }
            event_click?.Invoke();
            return false;
        }
        public void OnOverHandler(){
            event_over?.Invoke();
        }
        public void OnOutHandler(){
            event_out?.Invoke();
        }
    }

    public struct ComponentAttribute{
        public string component;
        public string property;
        public ComponentAttribute(string _component, string _property){
            component = _component;
            property = _property;
        }

        public override string ToString(){
            return component + " : " + property;
        }
    }
}
