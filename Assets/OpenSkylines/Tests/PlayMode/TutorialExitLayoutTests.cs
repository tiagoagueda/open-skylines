using System.Collections;
using NUnit.Framework;
using OpenSkylines.Core.Tutorials;
using OpenSkylines.UI;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace OpenSkylines.Tests
{
    public class TutorialExitLayoutTests
    {
        TutorialProfile previousProfile;

        [UnityTest]
        public IEnumerator PauseAndSaveDialogsStayCentredAboveTheTutorialToolbar()
        {
            previousProfile = TutorialProfile.Local;
            TutorialProfile.Local = new TutorialProfile();
            TutorialSession.Next = Tutorial.ParseFile("test", "layout.toml", "name = \"Layout\"\n[wait]\ntext = \"Wait here.\"");
            yield return SceneManager.LoadSceneAsync(GameFlow.CityScene);
            yield return null;
            Assert.That(TutorialSession.Active, Is.Not.Null);

            var hud = Object.FindAnyObjectByType<Hud>().GetComponent<UIDocument>().rootVisualElement;
            var toolbar = hud.Q(className: "os-toolbar");
            var menuButton = hud.Q(className: "os-topbar-section").Q<Button>();
            using (var submit = NavigationSubmitEvent.GetPooled())
            {
                submit.target = menuButton;
                menuButton.SendEvent(submit);
            }
            yield return null;
            yield return null;
            var root = HudLayout.ModalRoot();
            CheckDialog(root, toolbar);
            var pause = root.Q(className: "os-modal");
            GameFlow.AskBeforeLeaving(() => Assert.Fail("Opening the prompt must not exit the city."));
            yield return null;
            Assert.That(root.Q(className: "os-modal"), Is.Not.SameAs(pause));
            CheckDialog(root, toolbar);
        }

        static void CheckDialog(VisualElement root, VisualElement toolbar)
        {
            var screen = root.panel.visualTree.worldBound;
            var dialog = root.Q(className: "os-modal").worldBound;
            Assert.That(dialog.width, Is.GreaterThan(0));
            Assert.That(dialog.height, Is.GreaterThan(0));
            Assert.That(toolbar.worldBound.height, Is.GreaterThan(0));
            Assert.That(Vector2.Distance(dialog.center, screen.center), Is.LessThan(2f));
            Assert.That(dialog.xMin, Is.GreaterThanOrEqualTo(screen.xMin));
            Assert.That(dialog.yMin, Is.GreaterThanOrEqualTo(screen.yMin));
            Assert.That(dialog.xMax, Is.LessThanOrEqualTo(screen.xMax));
            Assert.That(dialog.yMax, Is.LessThanOrEqualTo(screen.yMax));
            Assert.That(dialog.Overlaps(toolbar.worldBound), Is.False);
            var atToolbar = root.panel.Pick(toolbar.worldBound.center);
            Assert.That(atToolbar == root || root.Contains(atToolbar), Is.True, "The backdrop must intercept clicks over the toolbar.");
        }

        [UnityTearDown]
        public IEnumerator LeaveTutorial()
        {
            TutorialSession.Next = null;
            yield return SceneManager.LoadSceneAsync(GameFlow.MenuScene);
            TutorialProfile.Local = previousProfile;
        }
    }
}
