using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace USceneGraph.Unity.Editor
{
    public static class SceneGraphGenerator
    {
        public static bool Generate(SceneGenerationProfile profile)
        {
            var plan = Prepare(profile, EditorUserBuildSettings.activeBuildTarget);
            if (!plan.Write()) return false;
            AssetDatabase.Refresh();
            return true;
        }

        internal static string ViewPath(SceneGenerationProfile profile, string id)
        {
            var folder = Path.GetDirectoryName(AssetDatabase.GetAssetPath(profile))?.Replace('\\', '/');
            if (string.IsNullOrEmpty(folder) || folder != "Assets" && !folder.StartsWith("Assets/", StringComparison.Ordinal))
                throw new ArgumentException("Assets 内に保存した生成設定を指定してください。");
            return folder + "/" + SceneBindingSource.ViewName(id) + ".cs";
        }

        public static MonoScript FindView(SceneGenerationProfile profile, string screenId)
        {
            var screen = profile.catalog.navigation.screens.FirstOrDefault(s => s.id == screenId);
            return screen != null && screen.viewScript ? screen.viewScript :
                AssetDatabase.LoadAssetAtPath<MonoScript>(ViewPath(profile, screenId));
        }

        /// <summary>Create a user-owned partial once. Never replace an existing script or orphaned metadata.</summary>
        public static string CreateView(SceneGenerationProfile profile, string screenId, bool generateBindings = false) =>
            CreateViews(profile, screenId ?? throw new ArgumentNullException(nameof(screenId)), generateBindings).Single();

        /// <summary>Preflight all paths before writing any script. Re-running preserves user edits.</summary>
        public static string[] CreateMissingViews(SceneGenerationProfile profile, bool generateBindings = false) =>
            CreateViews(profile, null, generateBindings);

        private static string[] CreateViews(SceneGenerationProfile profile, string id, bool generateBindings)
        {
            if (!profile || !profile.catalog || !profile.catalog.navigation)
                throw new ArgumentException("画面構成を持つ Scene Catalog を指定してください。");
            var screens = profile.catalog.navigation.screens;
            if (id != null && !screens.Any(s => s.id == id))
                throw new ArgumentException("登録されていない画面です。 " + id);
            var source = new SceneBindingSource(profile.targetNamespace);
            var all = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pending = new List<(string Path, string Content)>();
            foreach (var screen in screens.OrderBy(s => s.id, StringComparer.Ordinal))
            {
                var path = ViewPath(profile, screen.id);
                if (!all.Add(path)) throw new IOException("ビューのファイル名が重複しています。 " + path);
                if (id != null && screen.id != id) continue;
                if (id == null && (screen.viewScript || File.Exists(path))) continue;
                if (screen.viewScript) throw new IOException("割り当て済みのビューがあります。 " + screen.id);
                if (File.Exists(path) || File.Exists(path + ".meta") || Directory.Exists(path))
                    throw new IOException("同名のファイルがあります。 " + path);
                var view = source.View(screen, profile.viewTemplate ? profile.viewTemplate.text : null);
                pending.Add((path, view.Content));
            }
            if (!generateBindings && pending.Count == 0) return Array.Empty<string>();
            if (EditorApplication.isCompiling || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("コンパイル終了後、編集モードで作成してください。");
            var plan = Prepare(profile, EditorUserBuildSettings.activeBuildTarget);
            bool changed = generateBindings && plan.Write();
            if (!generateBindings) plan.Verify();
            try
            {
                foreach (var item in pending)
                    if (!ProjectWindowUtil.CreateScriptAssetWithContent(item.Path, item.Content))
                        throw new IOException("スクリプトを作成できません。 " + item.Path);
            }
            finally { if (changed) AssetDatabase.Refresh(); }
            return pending.Select(item => item.Path).ToArray();
        }

        public static void Verify(SceneGenerationProfile profile, BuildTarget target, bool development)
        {
            if (profile.includeDebug && !development)
                throw new InvalidOperationException("通常ビルドにデバッグ用カタログを使用できません。");
            Prepare(profile, target).Verify();
            if (profile.requireAnalyzer) AnalyzerIntegration.Verify(profile);
        }

        internal static void Reveal(SceneGenerationProfile profile, int line)
        {
            Prepare(profile, EditorUserBuildSettings.activeBuildTarget).Verify();
            var data = File.ReadAllText(profile.Directory + "/" + GeneratedSceneFiles.Sources);
            var row = JsonUtility.FromJson<SceneSourceMap>(data).rows.FirstOrDefault(r => r.line == line);
            if (row == null || string.IsNullOrEmpty(row.key)) throw new ArgumentException("シーンの行を指定してください。");
            SceneGraphWindow.Reveal(profile.catalog, row.key);
        }

        [UnityEditor.Callbacks.OnOpenAsset]
        private static bool OpenSource(EntityId instance, int line)
        {
            if (line < 1 || EditorApplication.isPlayingOrWillChangePlaymode) return false;
            var path = AssetDatabase.GetAssetPath(EditorUtility.EntityIdToObject(instance));
            if (Path.GetFileName(path) != GeneratedSceneFiles.Snapshot) return false;
            var profile = SceneGenerationProfile.Active().FirstOrDefault(p => path == p.Directory + "/" + GeneratedSceneFiles.Snapshot);
            if (!profile) return false;
            try { Reveal(profile, line); return true; }
            catch (Exception error) { Debug.LogWarning(error.Message, profile); return false; }
        }

        internal static GeneratedSceneFiles Prepare(SceneGenerationProfile profile, BuildTarget target)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("編集モードで実行してください。");
            if (!profile || !profile.catalog) throw new ArgumentException("Scene Catalog を指定してください。");
            var other = SceneGenerationProfile.Active().FirstOrDefault(p => p != profile);
            if (other) throw new ArgumentException("有効な別の Generation Profile があります。 " + other.name);
            var name = profile.Directory + "/" + GeneratedSceneFiles.Snapshot;
            if (AssetDatabase.GetAllAssetPaths().Any(p => p.StartsWith("Assets/", StringComparison.Ordinal) &&
                Path.GetFileName(p).Equals(GeneratedSceneFiles.Snapshot, StringComparison.OrdinalIgnoreCase) && p != name))
                throw new ArgumentException("解析入力が重複しています。 " + GeneratedSceneFiles.Snapshot);

            var asset = profile.catalog;
            string source = Saved(asset);
            string location = Saved(profile);
            if (asset.navigation) Saved(asset.navigation);
            if (asset.world) Saved(asset.world);
            var catalog = asset.Build(profile.includeDebug);
            if (!profile.includeDebug)
                foreach (var debug in asset.scenes.Where(s => s.debugOnly))
                {
                    if (SceneUtility.GetBuildIndexByScenePath(debug.assetPath) >= 0)
                        throw new ArgumentException("デバッグ用シーンが通常の Scene List に含まれます。 " + debug.assetPath);
                    if (SceneDelivery.Find(debug.assetPath).Included)
                        throw new ArgumentException("デバッグ用シーンが Addressables のビルド対象です。 " + debug.assetPath);
                }

            var reader = new SceneIndex();
            var index = new Dictionary<string, IndexedScene>();
            foreach (var key in catalog.LoadOrder)
            {
                var path = catalog[key].AssetId;
                if (profile.includeDebug && catalog[key].LocationKey == null && SceneUtility.GetBuildIndexByScenePath(path) < 0)
                    throw new InvalidOperationException("開発ビルドの Scene List に登録してください。 " + path);
                var scene = reader.Read(path, true);
                if (scene.Unsaved) throw new InvalidOperationException("シーンを保存してください。 " + path);
                index.Add(path, scene);
            }
            var doc = GraphDocument.Authoring(asset, index, profile.includeDebug);
            if (doc.Issues.Count > 0) throw new InvalidOperationException(string.Join("\n", doc.Issues));
            var unknown = doc.Edges.FirstOrDefault(edge => edge.Unverified);
            if (unknown != null)
                throw new InvalidOperationException($"未検証の公開先　{unknown.From.Key} → {unknown.To.Key}/{unknown.ExportId}");
            foreach (var service in catalog.Services)
            {
                var info = index[catalog[service.Provider].AssetId];
                var row = info.Exports.FirstOrDefault(e => e.Id == service.ExportId);
                if (row == null ? !info.HasController : !row.Required || row.Contract != service.Contract)
                    throw new InvalidOperationException("USG007 必須の公開がありません。 " + service.Name);
            }
            var generator = new SceneBindingSource(profile.targetNamespace);
            var authoring = new SourceRows(source);
            authoring.Add("version 1", "", "schema");
            authoring.Input("profile", profile.targetNamespace, profile.includeDebug, profile.requireAnalyzer,
                asset.preloadDepth, asset.maxPreloads, asset.preloadBudgetMiB);
            foreach (var assembly in profile.assemblies.OrderBy(v => v, StringComparer.Ordinal)) authoring.Input("asmdef", assembly);
            foreach (var key in catalog.LoadOrder.OrderBy(k => k))
            {
                var definition = catalog[key];
                var path = definition.AssetId;
                var info = index[path];
                var id = Escape(key.Value);
                var field = "scenes[" + key.Value + "]";
                authoring.Add("scene " + id, key.Value, field);
                if (definition.LocationKey == null)
                    authoring.Add($"asset {id} {SceneUtility.GetBuildIndexByScenePath(path)} {Escape(path)}",
                        key.Value, field + ".assetPath", assetPath: path);
                else
                {
                    var alias = SceneDelivery.Find(path).Address;
                    var suffix = string.IsNullOrEmpty(alias) ? "" : " " + Escape(alias);
                    authoring.Add($"addressable {id} {definition.LocationKey} {Escape(path)}{suffix}",
                        key.Value, field + ".addressableGuid", assetPath: path);
                    authoring.Input("addressable", definition.LocationKey, alias);
                }
                authoring.Input("scene", key.Value, AssetDatabase.AssetPathToGUID(path), definition.EstimatedMiB,
                    definition.PreloadPriority, info.HasController);
                foreach (var next in definition.Requires)
                    authoring.Add($"requires {id} {Escape(next.Value)}", key.Value, field + ".requires", next.Value);
                foreach (var next in definition.PreloadTargets)
                    authoring.Add($"route {id} {Escape(next.Value)}", key.Value, field + ".preloadTargets", next.Value);
                foreach (var export in info.Exports.OrderBy(e => e.Id, StringComparer.Ordinal))
                {
                    authoring.Input("export", key.Value, export.Id, export.Contract, export.Required);
                    generator.Export(key.Value, export.Id, export.Contract);
                }
                foreach (var reference in info.References.OrderBy(r => r.Key, StringComparer.Ordinal)
                    .ThenBy(r => r.Id, StringComparer.Ordinal).ThenBy(r => r.Location.ObjectPath, StringComparer.Ordinal)
                    .ThenBy(r => r.Location.Field, StringComparer.Ordinal))
                {
                    var loc = reference.Location;
                    authoring.Input("reference", key.Value, reference.Key, reference.Id, reference.Contract,
                        loc.ComponentIndex, string.Join(".", loc.Route));
                    authoring.Add($"observe {id} {Escape(reference.Key)}", key.Value,
                        $"{loc.ObjectPath}/{loc.Component}.{loc.Field}", reference.Key, path);
                }
                generator.Scene(definition);
            }
            foreach (var service in catalog.Services)
            {
                generator.Service(service);
                authoring.Input("service", service.Name, service.Provider.Value, service.ExportId, service.Contract);
                foreach (var consumer in service.RequiredBy)
                    authoring.Add($"service {Escape(consumer.Value)} {Escape(service.Provider.Value)}",
                        consumer.Value, "services[" + service.Name + "].requiredBy", service.Provider.Value);
            }

            if (asset.navigation)
            {
                var nav = asset.navigation;
                authoring.Input("navigation", GuidOf(nav), nav.router, nav.transition, nav.order, nav.preloadDepth,
                    nav.maxPreloads, nav.preloadBudgetMiB, nav.unpreloadAdjacentDepth, nav.maxResidentMiB, nav.manageLoadingPriority);
                var destinations = nav.screens.ToDictionary(s => s.id, StringComparer.Ordinal);
                var exits = nav.routes.ToLookup(r => r.from, r => destinations[r.to], StringComparer.Ordinal);
                foreach (var s in nav.sessions.OrderBy(s => s.id, StringComparer.Ordinal))
                {
                    generator.Session(s);
                    authoring.Input("session", s.id, s.parent, s.arguments, s.order, s.effect);
                    authoring.Requirements(s.scenes, s.requiredServices);
                }
                foreach (var screen in nav.screens.OrderBy(s => s.id, StringComparer.Ordinal))
                {
                    if (screen.viewScript)
                        authoring.Input("view", screen.id, GuidOf(screen.viewScript), SceneBindingSource.ViewType(screen, screen.viewScript).FullName);
                    generator.Screen(screen, exits[screen.id]);
                    authoring.Input("screen", screen.id, screen.session, screen.root, screen.singleInstance,
                        screen.arguments, screen.result, screen.dismissOnBack, screen.skipBack, screen.treeParent,
                        screen.shortcut, screen.shortcutScope, screen.preloadAll, screen.effect, screen.backResult,
                        screen.generateArguments, screen.preparationMiB);
                    authoring.Requirements(screen.scenes, screen.requiredServices);
                }
                foreach (var link in nav.routes.OrderBy(l => l.from, StringComparer.Ordinal).ThenBy(l => l.to, StringComparer.Ordinal))
                    authoring.Input("link", link.from, link.to, link.preload, link.priority, link.order, link.effect);
            }
            if (asset.world)
            {
                var world = asset.world;
                authoring.Input("world", GuidOf(world), world.cellSize, world.enterRadius, world.exitRadius,
                    world.exitGraceSeconds, world.preloadRadius, world.maxResidentMiB, world.concurrentRequests);
                foreach (var area in world.areas.OrderBy(a => a.key, StringComparer.Ordinal))
                    authoring.Input("area", area.key, area.bounds.x, area.bounds.y, area.bounds.width, area.bounds.height, area.priority);
            }
            return new GeneratedSceneFiles(profile.Directory, AssetDatabase.AssetPathToGUID(location),
                AssetDatabase.AssetPathToGUID(source), target.ToString(), authoring.Inputs.ToString(),
                authoring.Snapshot.ToString(), generator.Build(catalog), authoring.Map);
        }

        private static string Saved(Object asset)
        {
            if (!EditorUtility.IsPersistent(asset) || EditorUtility.IsDirty(asset))
                throw new InvalidOperationException("アセットを保存してください。 " + asset.name);
            return AssetDatabase.GetAssetPath(asset);
        }

        private static string GuidOf(Object asset) => AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(asset));
        private static string Escape(string value) => Uri.EscapeDataString(value ?? "");

        private sealed class SourceRows
        {
            private readonly string _source;
            internal readonly SceneSourceMap Map = new();
            internal readonly StringBuilder Snapshot = new(), Inputs = new();
            internal SourceRows(string source) => _source = source;
            internal void Add(string line, string key, string field, string target = "", string assetPath = null)
            {
                var path = assetPath ?? _source;
                Map.rows.Add(new SceneSourceMap.Origin { line = Map.rows.Count + 1, key = key, asset = path, field = field,
                    guid = AssetDatabase.AssetPathToGUID(path), destination = target });
                Snapshot.Append(line).Append('\n');
                Input("row", line);
            }
            internal void Requirements(string[] scenes, string[] services)
            {
                foreach (var scene in scenes.OrderBy(s => s, StringComparer.Ordinal)) Input("uses", scene);
                foreach (var id in services.OrderBy(s => s, StringComparer.Ordinal)) Input("needs", id);
            }
            internal void Input(params object[] values)
            {
                foreach (var item in values)
                    Inputs.Append(Escape(item is float v ? v.ToString("R", CultureInfo.InvariantCulture) :
                        Convert.ToString(item, CultureInfo.InvariantCulture))).Append(' ');
                Inputs.Append('\n');
            }
        }
    }
}
