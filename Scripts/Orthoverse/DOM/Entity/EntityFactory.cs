using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace Orthoverse.DOM.Entity
{
    public class EntityFactory
    {
        public static void init(){
            EntityTemplate.addEntityTemplate("a-box",typeof(ABox));
            EntityTemplate.addEntityTemplate("a-sphere",typeof(ASphere));
            EntityTemplate.addEntityTemplate("a-plane",typeof(APlane));
            EntityTemplate.addEntityTemplate("a-circle",typeof(ACircle));
            EntityTemplate.addEntityTemplate("a-image",typeof(AImage));
            EntityTemplate.addEntityTemplate("a-curvedimage",typeof(ACurvedImage));
            EntityTemplate.addEntityTemplate("a-text",typeof(AText));
            EntityTemplate.addEntityTemplate("a-ring",typeof(ARing));
            EntityTemplate.addEntityTemplate("a-octahedron",typeof(AOctahedron));
            EntityTemplate.addEntityTemplate("a-triangle",typeof(ATriangle));
            EntityTemplate.addEntityTemplate("a-gltf-model",typeof(AGltfModel));
            EntityTemplate.addEntityTemplate("a-vrm-model",typeof(AVrmModel));
            EntityTemplate.addEntityTemplate("a-entity",typeof(AEntity));
            EntityTemplate.addEntityTemplate("a-scene",typeof(AScene));
            EntityTemplate.addEntityTemplate("a-cone",typeof(ACone));
            EntityTemplate.addEntityTemplate("a-cylinder",typeof(ACylinder));
            EntityTemplate.addEntityTemplate("a-torus",typeof(ATorus));
        }
    }
}
