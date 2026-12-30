using Companion.Core.UI;
using Companion.Core.XR;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.UI;

namespace Companion.Apps.Scan
{
    /// Direct touch on the small wrist targets should not require lifting the fingertip
    /// straight out through a moving button. Keep conventional click-on-release for rays,
    /// controllers and all confirmation controls. Never infer a touch from a hover.
    [DisallowMultipleComponent, RequireComponent(typeof(Button))]
    internal sealed class AuraTouchAction : MonoBehaviour, IPointerDownHandler
    {
        public void OnPointerDown(PointerEventData data)
        {
            if (!data.eligibleForClick || data.button != PointerEventData.InputButton.Left ||
                !(data is TrackedDeviceEventData tracked) || !(tracked.interactor is XRPokeInteractor poke))
                return;

            var point = poke.GetComponent<PokePoint>();
            if (point == null || !point.Allowed || (point.Current != PokePoint.Source.HandJoint &&
                                                    point.Current != PokePoint.Source.HandProfile)) return;
            Button button = GetComponent<Button>();
            if (!button.IsActive() || !button.IsInteractable()) return;

            // Consume this press so a same-target release cannot perform the action a second time.
            data.eligibleForClick = false;
            if (Debug.isDebugBuild) Debug.Log(XrInputDiagnostics.Tag + " contact " + name + " by " + poke.name);
            CompanionRig.Instance?.Sounds?.Play(UiSound.Click);
            button.onClick.Invoke();
        }
    }
}
