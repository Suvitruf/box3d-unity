using UnityEditor;
using UnityEngine;

namespace Box3D.Tests
{
    internal static class TestObjects
    {
        /// <summary>Destroys a test object for good. Shapes add their Box3DBody through Undo, and the
        /// test runner reverts Undo after the run, which would bring the object back into the open scene.</summary>
        public static void Destroy(GameObject go)
        {
            if (!go) return;
            Undo.ClearUndo(go);
            Object.DestroyImmediate(go);
        }
    }
}
