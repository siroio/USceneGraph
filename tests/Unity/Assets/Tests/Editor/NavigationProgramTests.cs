using System;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;
using UnityEngine;
using USceneGraph.Navigation;
using USceneGraph.Fixtures;
using USceneGraph.Fixtures.Generated;
using USceneGraph.Unity;
using USceneGraph.Unity.Editor;
using Object = UnityEngine.Object;

namespace USceneGraph.Tests
{
    public sealed class NavigationProgramTests
    {
        private NavigationCatalogAsset _asset;
        private SceneCatalog _catalog;

        [SetUp]
        public void SetUp()
        {
            _asset = Object.Instantiate(AssetDatabase.LoadAssetAtPath<NavigationCatalogAsset>(Paths.Navigation));
            _catalog = SceneBindings.CreateCatalog();
        }

        [TearDown]
        public void Clean()
        {
            Undo.ClearUndo(_asset);
            Object.DestroyImmediate(_asset);
        }

        [Test]
        public void ProjectSettingsUsesTheExistingGenerationProfileAndNativeInspector()
        {
            var settings = SceneGraphSettings.Create();
            Assert.That(settings.scope, Is.EqualTo(SettingsScope.Project));
            var root = new VisualElement();
            try
            {
                settings.OnActivate("", root);
                Assert.That(root.Query<InspectorElement>().ToList(), Has.Count.EqualTo(1));
                Assert.That(root.Q<HelpBox>("profile-status").style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(root.Q<Foldout>().text, Does.Contain("ビルド対象"));
                var profile = SceneGenerationProfile.Active().Single();
                Assert.That(root.Query<Label>().ToList().Any(label => label.text.Contains(profile.Directory)), Is.True);
                Assert.That(root.Query<Button>().ToList().Any(button => button.text == "Navigation Graph"), Is.True);
                Assert.That(EditorUtility.IsDirty(profile), Is.False);
            }
            finally { settings.OnDeactivate(); root.Clear(); }
        }

        [Test]
        public void ViewTemplateUsesTheSameSafeTypeNamesAsTheBindings()
        {
            var writer = new SceneBindingSource("Game.Typed");
            var home = _asset.screens.Single(s => s.id == "Home");
            var confirm = _asset.screens.Single(s => s.id == "Confirm");
            var view = writer.View(confirm);
            Assert.That(view.Name, Is.EqualTo("Nav_Confirm"));
            Assert.That(view.Content, Does.Contain("Nav_Confirm.Parameter arguments"));
            Assert.That(view.Content, Does.Contain("new ToolkitScreen"));
            var custom = writer.View(home, "#NAMESPACE#.#SCRIPTNAME#(#ARGUMENTS#)");
            Assert.That(custom.Content, Is.EqualTo("@Game.@Typed.Nav_Home(global::@System.@Int32)"));
            Assert.Throws<ArgumentException>(() => writer.View(home, "#SCRIPTNAME#"));
            home.arguments = "System.String; unsafe";
            Assert.Throws<ArgumentException>(() => writer.View(home));
        }

        private static NavigationBindings Views()
        {
            var views = new NavigationBindings();
            SceneBindings.BindSession_Lobby(views, null);
            SceneBindings.Nav_Home.Bind(views, (_, _) => throw new Exception());
            SceneBindings.Nav_Party.Bind(views, (_, _) => throw new Exception());
            SceneBindings.Nav_Battle.Bind(views, (_, _) => throw new Exception());
            SceneBindings.Nav_Confirm.Bind(views, (_, _) => throw new Exception());
            return views;
        }

        [Test]
        public void GeneratedFactoriesNextAndCatalogCompileTogetherWithoutCreatingViews()
        {
            _asset.router = RouterMode.Tree;
            _asset.routes[0].preload = false;
            _asset.routes[0].order = TransitionOrder.Cross;
            var home = _asset.screens.Single(s => s.id == "Home");
            home.preloadAll = true;
            var battle = _asset.screens.Single(s => s.id == "Battle");
            battle.shortcut = Shortcut.Scoped;
            battle.shortcutScope = home.id;
            _asset.sessions[0].order = TransitionOrder.OutIn;
            var program = _asset.Bind(Views(), _catalog);
            var root = SceneBindings.Screen_Home(program);
            var party = SceneBindings.Nav_Home.Next.To_Party(program);
            var target = SceneBindings.Nav_Party.Next.To_Battle(program);
            Assert.That(SceneBindings.Nav_Home.Next.All(program), Is.EqualTo(new ScreenDefinition[] { party }));
            Assert.That(SceneBindings.Nav_Battle.Next.All(program), Is.Empty);
            Assert.That(program.Map.Allows(root, target));
            Assert.That(program.Map.ParentOf(target), Is.SameAs(party));
            Assert.That(program.Map.Routes[0].Preload);
            Assert.That(program.Map.Routes[0].Order, Is.EqualTo(TransitionOrder.Cross));
            Assert.That(SceneBindings.Session_Lobby(program).Order, Is.EqualTo(TransitionOrder.OutIn));
            Assert.That(SceneBindings.Dialog_Confirm(program), Is.TypeOf<Dialog<SceneBindings.Nav_Confirm.Parameter, bool>>());
            Assert.That(target, Is.InstanceOf<Screen<int, bool>>());
            Assert.That(SceneBindings.Session_Lobby(program), Is.TypeOf<Session<int>>());
            _asset.routes[0].effect = "Fade";
            Assert.Throws<ArgumentException>(() => _asset.Bind(Views(), _catalog));
            var bound = _asset.Bind(Views().Effect("Fade", () => new ToolkitFade(
                new UnityEngine.UIElements.VisualElement(), Color.black)), _catalog);
            Assert.That(bound.Options.CreateEffect, Is.Not.Null);
        }

        [Test]
        public void MissingTreeParentAndInvalidParameterFailEarlyButStackAllowsFreeScreens()
        {
            _asset.routes = Array.Empty<NavigationCatalogAsset.Link>();
            _asset.router = RouterMode.Tree;
            Assert.Throws<ArgumentException>(() => _asset.Validate(_catalog));
            _asset.router = RouterMode.Stack;
            _asset.Validate(_catalog);
            _asset.screens[0].generateArguments = true;
            Assert.Throws<ArgumentException>(() => _asset.Bind(Views(), _catalog));
            var writer = new SceneBindingSource("Game.Typed");
            writer.Screen(_asset.screens[0]);
            Assert.That(writer.Build(_catalog), Does.Contain("sealed partial class Parameter")
                .And.Contain("abstract partial class View").And.Contain("static class Next"));
        }
    }
}
