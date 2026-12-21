using System;
using System.IO;
using Companion.Core;
using Companion.Core.Devices;
using Companion.Core.Net;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Companion.Build
{
    /// Inject only into the player's scene copy. The Editor and unconfigured builds remain unchanged.
    public sealed class DiagnosticsBuild : IProcessSceneWithReport
    {
        public int callbackOrder => 0;

        public void OnProcessScene(Scene scene, BuildReport report)
        {
            var profile = BuildContext.Current;
            if (profile == null || report == null || BuildContext.JunePreview) return;
            string product = profile.ProductId;
            // The standalone session viewer has no settings surface.
            if (product == "scan" && profile.Device == CompanionDevice.MacOS) return;
            string variable = product.ToUpperInvariant() + "_SENTRY_DSN";
            string dsn = Array.IndexOf(Environment.GetCommandLineArgs(), "-readDiagnosticsFile") >= 0
                ? File.ReadAllText(".companion-diagnostics/" + product)
                : Environment.GetEnvironmentVariable(variable);
            if (string.IsNullOrEmpty(dsn)) return;
            if (DiagnosticTarget.Parse(product, dsn) == null)
                throw new BuildFailedException("Invalid public Sentry project address in " + variable);
            var root = new GameObject("Optional diagnostics");
            SceneManager.MoveGameObjectToScene(root, scene);
            root.AddComponent<OptionalDiagnostics>().Configure(product, dsn);
        }
    }
}
