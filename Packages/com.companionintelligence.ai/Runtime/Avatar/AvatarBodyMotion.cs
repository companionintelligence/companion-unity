using Companion.AI.Unity;
using Companion.AI;
using UnityEngine;

namespace Companion.AI.Avatar
{
    /// <summary>
    /// Adds quiet breathing and conversation-state posture to the model's spine. Gaze owns the root yaw and head;
    /// lip sync and blink own facial blend shapes. This component writes only the spine and upper-chest bones.
    /// </summary>
    public sealed class AvatarBodyMotion : MonoBehaviour
    {
        [SerializeField] private AvatarRig rig;
        [SerializeField] private ConversationRunner conversation;
        [SerializeField, Range(0.1f, 5f)] private float response = 2.2f;
        [SerializeField, Range(0f, 3f)] private float breathingDegrees = 0.45f;
        [SerializeField, Range(0f, 2f)] private float speakingDegrees = 0.65f;

        private Transform _spine;
        private Transform _chest;
        private Quaternion _spineRest;
        private Quaternion _chestRest;
        private Vector3 _pose;
        private float _phase;
        private bool _hasSpineRest;
        private bool _hasChestRest;

        public void Configure(AvatarRig avatarRig, ConversationRunner runner)
        {
            rig = avatarRig;
            conversation = runner;
            BindBones();
        }

        private void Awake()
        {
            if (rig == null) rig = GetComponent<AvatarRig>();
            BindBones();
        }

        private void BindBones()
        {
            _spine = _chest = null;
            _hasSpineRest = _hasChestRest = false;
            if (rig == null) return;
            rig.EnsureAvatar();
            var root = rig.AvatarRoot;
            if (root == null) return;

            _spine = AvatarRig.FindBone(root, "Spine");
            _chest = AvatarRig.FindBone(root, "Spine2", "Chest", "UpperChest", "Spine1");
            if (_chest == _spine) _chest = null;
            if (_spine != null)
            {
                _spineRest = _spine.localRotation;
                _hasSpineRest = true;
            }
            if (_chest != null)
            {
                _chestRest = _chest.localRotation;
                _hasChestRest = true;
            }
        }

        private void LateUpdate()
        {
            if (!_hasSpineRest && !_hasChestRest) return;

            float delta = Time.deltaTime;
            _phase += delta;
            Vector3 target = TargetPose();
            _pose = Vector3.Lerp(_pose, target, 1f - Mathf.Exp(-response * delta));

            float breath = Mathf.Sin(_phase * (Mathf.PI * 2f / 3.6f)) * breathingDegrees;
            bool speaking = conversation != null &&
                            conversation.SpeechPlayer != null &&
                            conversation.SpeechPlayer.Source != null &&
                            conversation.SpeechPlayer.Source.isPlaying;
            float speechBeat = speaking ? Mathf.Sin(_phase * Mathf.PI * 5.2f) * speakingDegrees : 0f;

            if (_hasSpineRest)
                _spine.localRotation = _spineRest * Quaternion.Euler(_pose.x + breath * 0.35f, 0f, _pose.z);
            if (_hasChestRest)
                _chest.localRotation = _chestRest * Quaternion.Euler(_pose.y + breath + speechBeat, 0f, _pose.z * 0.6f);
        }

        private Vector3 TargetPose()
        {
            if (conversation == null) return Vector3.zero;
            if (conversation.IsListening) return new Vector3(1.1f, 0f, 0.35f);
            if (conversation.SpeechPlayer != null &&
                conversation.SpeechPlayer.Source != null &&
                conversation.SpeechPlayer.Source.isPlaying)
                return new Vector3(0.2f, 0f, 0f);
            if (conversation.IsTranscribing || conversation.State != ConversationState.Idle)
                return new Vector3(-0.8f, -0.5f, -0.7f);
            return Vector3.zero;
        }
    }
}
