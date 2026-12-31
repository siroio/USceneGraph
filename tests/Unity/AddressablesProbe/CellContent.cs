using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using USceneGraph.Unity;

namespace USceneGraph.PackageProbe
{
    /// <summary>負荷試験用プロジェクトの区画ごとに、地形と固有のテクスチャを保存する。</summary>
    internal static class CellContent
    {
        /// <summary>地表を格子に分割する一辺の数。</summary>
        private const int Segments = 96;

        /// <summary>実際にロードする描画用オブジェクトを、検証専用シーンの Content の下にまとめる。</summary>
        internal static void Populate(int index)
        {
            string path = "Assets/Scenes/Packed/Cell" + index;
            var previous = SceneManager.GetActiveScene();
            var scene = EditorSceneManager.OpenScene(path + ".unity", OpenSceneMode.Additive);
            try
            {
                SceneManager.SetActiveScene(scene);
                CreateObjects(scene, index);
                if (!EditorSceneManager.SaveScene(scene)) throw new IOException(scene.path);
            }
            finally
            {
                if (previous.isLoaded) SceneManager.SetActiveScene(previous);
                EditorSceneManager.CloseScene(scene, true);
            }
        }

        /// <summary>区画のアセットを永続化し、Content 配下に地形と岩を配置する。</summary>
        private static void CreateObjects(Scene scene, int index)
        {
            var content = scene.GetRootGameObjects().Single().GetComponent<SceneEntry>().ContentRoot;
            var surface = Surface(index);
            var texture = GroundColor(index);
            var material = new Material(Shader.Find("Unlit/Texture")) { mainTexture = texture, name = "Ground" };
            string asset = "Assets/Scenes/Packed/" + surface.name + ".asset";
            AssetDatabase.CreateAsset(surface, asset);
            AssetDatabase.AddObjectToAsset(texture, asset);
            AssetDatabase.AddObjectToAsset(material, asset);
            AssetDatabase.SaveAssets();

            var patch = Place("Ground", content.transform, surface, material);
            patch.localPosition = new Vector3(index % 8 * 100, 0, index / 8 * 100);
            var cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            if (!cube) throw new InvalidOperationException("Missing built-in cube mesh.");
            for (int i = 0; i < 128; i++)
            {
                int x = 3 + (i % 16) * 6;
                int z = 6 + (i / 16) * 12;
                var prop = Place("Rock", patch, cube, material);
                prop.localPosition = new Vector3(x, Height(index, x, z), z);
                prop.localScale = new Vector3(2, 1 + (i + index) % 5, 3);
            }
        }

        /// <summary>同じ区画内の描画データを再利用し、各オブジェクトに独立した Transform を持たせる。</summary>
        private static Transform Place(string name, Transform parent, Mesh mesh, Material material)
        {
            var item = new GameObject(name);
            item.transform.SetParent(parent, false);
            item.AddComponent<MeshFilter>().sharedMesh = mesh;
            item.AddComponent<MeshRenderer>().sharedMaterial = material;
            return item.transform;
        }

        /// <summary>区画をまたいで連続する起伏を返す。</summary>
        private static float Height(int index, float x, float z) =>
            Mathf.Sin((index % 8 * 100 + x) * .08f) * Mathf.Cos((index / 8 * 100 + z) * .07f) * 3;

        /// <summary>各区画に固有の頂点・法線・UV・インデックスを持つメッシュを作る。</summary>
        private static Mesh Surface(int index)
        {
            const int stride = Segments + 1;
            var vertices = new Vector3[stride * stride];
            var uv = new Vector2[vertices.Length];
            var triangles = new int[Segments * Segments * 6];
            int t = 0;
            for (int z = 0; z < stride; z++)
            for (int x = 0; x < stride; x++)
            {
                int v = z * stride + x;
                uv[v] = new Vector2(x, z) / Segments;
                var point = uv[v] * 100;
                vertices[v] = new Vector3(point.x, Height(index, point.x, point.y), point.y);
                if (z == Segments || x == Segments) continue;
                triangles[t++] = v;
                triangles[t++] = v + stride;
                triangles[t++] = v + 1;
                triangles[t++] = v + 1;
                triangles[t++] = v + stride;
                triangles[t++] = v + stride + 1;
            }
            var mesh = new Mesh { name = "ProbeSurface" + index, vertices = vertices, uv = uv, triangles = triangles };
            mesh.RecalculateNormals();
            return mesh;
        }

        /// <summary>内容の異なる 1 MiB の画像を生成し、全区画が一つの軽い依存にまとまることを防ぐ。</summary>
        private static Texture2D GroundColor(int index)
        {
            const int side = 512;
            var texture = new Texture2D(side, side, TextureFormat.RGBA32, false) { name = "ProbeGround" + index };
            var pixels = new Color32[side * side];
            var random = new System.Random(index);
            for (int i = 0; i < pixels.Length; i++)
                pixels[i] = new Color32((byte)(80 + random.Next(32)), (byte)(110 + random.Next(40)), (byte)(60 + index), 255);
            texture.SetPixels32(pixels);
            texture.Apply(false);
            return texture;
        }
    }
}
