using System;
using Companion.Core.Devices;
using Companion.Perception;
using NUnit.Framework;
using UnityEngine;

namespace Companion.Apps.Scan.Tests
{
    /// How the planes the XR runtime finds are drawn: nothing, a faint fill, or small dots on see-through glasses. On the
    /// Aura every wall, floor and table top was drawn in Unity's error pink: a plane the app did not mean to draw kept a
    /// MeshRenderer with no material, and AR Foundation's ARPlaneMeshVisualizer switches that renderer on while the plane is
    /// tracked. So no plane may have a renderer without a material, and one that is not drawn has no renderer.
    public class ScanPlaneLookTests
    {
        [TearDown]
        public void DropTheTemplates() => ScanApp.DropTemplates();

        [Test]
        public void SeeThroughGlasses_GetDots_AndEveryOtherDisplayTheFaintFill()
        {
            Assert.AreEqual(ScanApp.PlaneLook.Dots, ScanApp.PlaneLookFor(true, DisplayKind.OpticalSeeThrough));
            Assert.AreEqual(ScanApp.PlaneLook.Fill, ScanApp.PlaneLookFor(true, DisplayKind.VideoPassthrough));
            Assert.AreEqual(ScanApp.PlaneLook.Fill, ScanApp.PlaneLookFor(true, DisplayKind.Screen));
        }

        [Test]
        public void WithThePlanesOff_NoDisplayDrawsThem()
        {
            foreach (DisplayKind display in Enum.GetValues(typeof(DisplayKind)))
            {
                Assert.AreEqual(ScanApp.PlaneLook.Hidden, ScanApp.PlaneLookFor(false, display), display.ToString());
            }
        }

        [Test]
        public void ADotsPlane_HasARendererWithTheDotsMaterial()
        {
            GameObject prefab = ScanApp.PlanePrefab(ScanApp.PlaneLook.Dots);
            var renderer = prefab.GetComponent<MeshRenderer>();
            Assert.That(renderer, Is.Not.Null);
            Assert.That(renderer.sharedMaterial, Is.Not.Null);
            Assert.AreEqual(SurfaceDots.ShaderName, renderer.sharedMaterial.shader.name);
            Assert.That(renderer.sharedMaterial.shader.isSupported, Is.True);
            Assert.AreEqual(SurfaceDots.Spacing, renderer.sharedMaterial.GetFloat("_Spacing"));
            Assert.AreEqual(SurfaceDots.RadiusInPixels, renderer.sharedMaterial.GetFloat("_Radius"));
        }

        [Test]
        public void AFillPlane_HasARendererWithAFaintMaterial()
        {
            var renderer = ScanApp.PlanePrefab(ScanApp.PlaneLook.Fill).GetComponent<MeshRenderer>();
            Assert.That(renderer, Is.Not.Null);
            Assert.That(renderer.sharedMaterial, Is.Not.Null);
            Assert.That(renderer.sharedMaterial.color.a, Is.LessThan(0.25f), "a faint fill: it must not cover the room");
        }

        [Test]
        public void APlaneThatIsNotDrawn_HasNoRendererForTheVisualizerToSwitchOn()
        {
            Assert.That(ScanApp.PlanePrefab(ScanApp.PlaneLook.Hidden).GetComponent<MeshRenderer>(), Is.Null);
        }

        [Test]
        public void NoLook_LeavesARendererWithoutAMaterial()
        {
            foreach (ScanApp.PlaneLook look in Enum.GetValues(typeof(ScanApp.PlaneLook)))
            {
                GameObject prefab = ScanApp.PlanePrefab(look);
                foreach (Renderer renderer in prefab.GetComponentsInChildren<Renderer>(true))
                {
                    Assert.That(renderer.sharedMaterial, Is.Not.Null, look + ": a renderer with no material draws in Unity's error pink");
                }
            }
        }

        [Test]
        public void ARoomMeshPart_HasARendererOnlyWithItsFaintMaterial_AndKeepsItsCollider()
        {
            MeshFilter hidden = ScanApp.MeshPrefab(false);
            Assert.That(hidden.GetComponent<MeshRenderer>(), Is.Null, "a part that is not drawn has no renderer to switch on, which would draw in Unity's error pink");
            Assert.That(hidden.GetComponent<MeshCollider>(), Is.Not.Null, "rays meet the room mesh through its collider");

            MeshFilter shown = ScanApp.MeshPrefab(true);
            var renderer = shown.GetComponent<MeshRenderer>();
            Assert.That(renderer, Is.Not.Null);
            Assert.That(renderer.sharedMaterial, Is.Not.Null);
            Assert.That(renderer.sharedMaterial.color.a, Is.LessThan(0.2f), "the room mesh is a faint surface");
            Assert.That(shown.GetComponent<MeshCollider>(), Is.Not.Null);
        }

        [Test]
        public void ThePlane_KeepsItsMeshAndColliderWhateverItsLook()
        {
            foreach (ScanApp.PlaneLook look in Enum.GetValues(typeof(ScanApp.PlaneLook)))
            {
                GameObject prefab = ScanApp.PlanePrefab(look);
                Assert.That(prefab.GetComponent<MeshFilter>(), Is.Not.Null, look.ToString());
                Assert.That(prefab.GetComponent<MeshCollider>(), Is.Not.Null, look + ": detection rays meet the plane through its collider");
            }
        }

        [Test]
        public void TheDotsMaterial_IsMintAndMostlyOpaque_SoADotShowsOnAnAdditiveDisplay()
        {
            Material material = SurfaceDots.CreateMaterial();
            try
            {
                Assert.That(material, Is.Not.Null);
                Color colour = material.GetColor("_Color");
                Assert.That(colour.a, Is.GreaterThanOrEqualTo(0.6f), "an additive display shows a dot as bright as its colour times its alpha");
                Assert.That(colour.g, Is.GreaterThan(colour.r));
            }
            finally
            {
                if (material != null) UnityEngine.Object.DestroyImmediate(material);
            }
        }
    }
}
