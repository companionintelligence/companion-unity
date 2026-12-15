using Companion.AI;
using Companion.AI.Unity;
using UnityEngine;

namespace Companion.AI.Avatar
{
    /// <summary>
    /// Mixes idle, listening, thinking, speaking and greeting poses onto the companion's skinned skeleton.
    /// The current GLB contains a skin but no authored animation clips, so these additive tracks keep the avatar
    /// expressive without an Animator Controller. Gaze owns the head, while this mixer owns torso and arm bones.
    /// </summary>
    public sealed class AvatarBodyMotion : MonoBehaviour
    {
        private enum Bone
        {
            Spine, Chest, LeftShoulder, LeftArm, LeftForeArm, LeftHand,
            RightShoulder, RightArm, RightForeArm, RightHand, Count
        }

        [SerializeField] private AvatarRig rig;
        [SerializeField] private ConversationRunner conversation;
        [SerializeField, Range(1f, 12f)] private float blendSpeed = 4.5f;
        [SerializeField, Range(0f, 3f)] private float breathingDegrees = 0.8f;
        [SerializeField, Range(0f, 20f)] private float speechGestureDegrees = 8f;

        [SerializeField] private bool presenter;
        public bool Presenter { get => presenter; set => presenter = value; }
        private readonly Quaternion[] _axes = new Quaternion[(int)Bone.Count];
        private readonly Transform[] _bones = new Transform[(int)Bone.Count];
        private readonly Quaternion[] _rest = new Quaternion[(int)Bone.Count];
        private Transform _boundRoot;
        private bool _hasBoundRig;
        private bool _hasBodyRig;
        private float _phase;
        private float _listeningWeight;
        private float _thinkingWeight;
        private float _speakingWeight;
        private float _frameBlendAlpha;
        private float _greetingTime = -1f;

        public bool HasBodyRig => _hasBodyRig;
        public string RigStatus => !_hasBoundRig ? "Avatar model is not loaded" : _hasBodyRig ? "Skinned body and arms ready" : "Partial skeleton; body gestures unavailable";

        public void Configure(AvatarRig avatarRig, ConversationRunner runner)
        {
            rig = avatarRig;
            conversation = runner;
            BindBones();
        }

        /// <summary>Plays a short one-time greeting gesture, then returns to the mixed idle pose.</summary>
        public void TriggerGreeting() => _greetingTime = 0f;

        private void Awake()
        {
            if (rig == null) rig = GetComponent<AvatarRig>();
            BindBones();
        }

        private void OnEnable() => BindBones();

        private void OnDisable() => RestoreRestPose();

        private void BindBones()
        {
            if (rig == null) rig = GetComponent<AvatarRig>();
            if (rig == null) return;
            rig.EnsureAvatar();
            Transform root = rig.AvatarRoot;
            if (root == null)
            {
                _boundRoot = null;
                _hasBoundRig = false;
                _hasBodyRig = false;
                return;
            }
            if (_hasBoundRig && _boundRoot == root) return;
            if (_hasBoundRig) RestoreRestPose();

            _boundRoot = root;
            _bones[(int)Bone.Spine] = AvatarRig.FindBone(root, "Spine");
            _bones[(int)Bone.Chest] = AvatarRig.FindBone(root, "Spine2", "Chest", "UpperChest", "Spine1");
            if (_bones[(int)Bone.Chest] == _bones[(int)Bone.Spine]) _bones[(int)Bone.Chest] = null;
            _bones[(int)Bone.LeftShoulder] = AvatarRig.FindBone(root, "LeftShoulder", "LeftClavicle");
            _bones[(int)Bone.LeftArm] = AvatarRig.FindBone(root, "LeftArm", "LeftUpperArm");
            _bones[(int)Bone.LeftForeArm] = AvatarRig.FindBone(root, "LeftForeArm", "LeftLowerArm");
            _bones[(int)Bone.LeftHand] = AvatarRig.FindBone(root, "LeftHand");
            _bones[(int)Bone.RightShoulder] = AvatarRig.FindBone(root, "RightShoulder", "RightClavicle");
            _bones[(int)Bone.RightArm] = AvatarRig.FindBone(root, "RightArm", "RightUpperArm");
            _bones[(int)Bone.RightForeArm] = AvatarRig.FindBone(root, "RightForeArm", "RightLowerArm");
            _bones[(int)Bone.RightHand] = AvatarRig.FindBone(root, "RightHand");

            for (int i = 0; i < _bones.Length; i++)
            {
                _rest[i] = _bones[i] != null ? _bones[i].localRotation : Quaternion.identity;
                _axes[i] = _bones[i] != null
                    ? Quaternion.Inverse(_bones[i].rotation) * transform.rotation
                    : Quaternion.identity;
            }

            _hasBodyRig = _bones[(int)Bone.Spine] != null &&
                          _bones[(int)Bone.LeftArm] != null && _bones[(int)Bone.RightArm] != null;
            _hasBoundRig = true;
        }

        private void LateUpdate() => Tick(Time.deltaTime, ResolveState());

        /// <summary>Deterministic update seam used by the rig checks and the live LateUpdate path.</summary>
        public void Tick(float deltaTime, AvatarMotionState state)
        {
            if (!_hasBoundRig) BindBones();
            if (!_hasBoundRig || deltaTime <= 0f) return;

            _phase += deltaTime;
            _frameBlendAlpha = 1f - Mathf.Exp(-blendSpeed * deltaTime);
            _listeningWeight = Damp(_listeningWeight, state == AvatarMotionState.Listening ? 1f : 0f, deltaTime);
            _thinkingWeight = Damp(_thinkingWeight, state == AvatarMotionState.Thinking ? 1f : 0f, deltaTime);
            _speakingWeight = Damp(_speakingWeight, state == AvatarMotionState.Speaking ? 1f : 0f, deltaTime);

            float breath = Mathf.Sin(_phase * (Mathf.PI * 2f / 3.7f)) * breathingDegrees;
            float beat = Mathf.Sin(_phase * 2.2f);
            float leftBeat = Mathf.Max(0f, beat);
            float rightBeat = Mathf.Max(0f, -beat);
            float greet = GreetingEnvelope(deltaTime);

            if (presenter && _hasBodyRig)
            {
                // Shift the weight through the rib cage while keeping the feet planted.
                // Let one elbow lead each phrase, leaving room for a quiet reset.
                float turn = Mathf.Sin(_phase * 1.24f);
                float left = _speakingWeight * Mathf.SmoothStep(0f, 1f, (turn + .16f) * 1.05f);
                float right = _speakingWeight * Mathf.SmoothStep(0f, 1f, (-turn + .08f) * 1.1f);
                Apply(Bone.Spine, new Vector3(breath * .55f + _listeningWeight, -6f, -.9f));
                Apply(Bone.Chest, new Vector3(breath * .58f, 3f + 4f * (right-left), 1.2f * turn));
                PresentArm(false, left, beat);
                PresentArm(true, Mathf.Max(right, greet), -beat);
                return;
            }
            Apply(Bone.Spine, new Vector3(
                breath * 0.35f + _listeningWeight * 1.4f - _thinkingWeight * 0.8f,
                0f,
                _listeningWeight * 0.35f + _thinkingWeight * 0.55f));
            Apply(Bone.Chest, new Vector3(
                breath + _listeningWeight * 2.8f - _thinkingWeight * 1.2f + _speakingWeight * 0.7f,
                beat * _speakingWeight * 0.55f,
                _listeningWeight * -0.45f + _thinkingWeight * 0.8f));

            float gesture = speechGestureDegrees * _speakingWeight;
            float greetWave = greet * (5f + Mathf.Sin(_phase * 12f) * 5f);
            float leftGesture = gesture * (0.15f + leftBeat * 0.85f);
            float rightGesture = gesture * (0.15f + rightBeat * 0.85f) + greetWave;
            Apply(Bone.LeftShoulder, new Vector3(-_listeningWeight * 2f, 0f, leftGesture * 0.16f));
            Apply(Bone.RightShoulder, new Vector3(-_listeningWeight * 2f, 0f, -rightGesture * 0.16f));
            Apply(Bone.LeftArm, new Vector3(-_listeningWeight * 5f - leftGesture * 0.45f, 0f, leftGesture * 0.8f));
            Apply(Bone.RightArm, new Vector3(-_listeningWeight * 5f - rightGesture * 0.45f, 0f, -rightGesture * 0.8f));
            Apply(Bone.LeftForeArm, new Vector3(_listeningWeight * 7f + leftGesture * 0.65f, 0f, -leftGesture * 0.12f));
            Apply(Bone.RightForeArm, new Vector3(_listeningWeight * 7f + rightGesture * 0.65f, 0f, rightGesture * 0.12f));
            Apply(Bone.LeftHand, new Vector3(leftGesture * 0.12f, 0f, leftGesture * 0.08f));
            Apply(Bone.RightHand, new Vector3(rightGesture * 0.12f, 0f, -rightGesture * 0.08f));
        }

        private void PresentArm(bool right, float weight, float beat)
        {
            float side = right ? 1f : -1f;
            Apply(right ? Bone.RightShoulder : Bone.LeftShoulder, new Vector3(-3f * weight, 0, side * weight * 3f));
            Apply(right ? Bone.RightArm : Bone.LeftArm,
                new Vector3(-4f - 22f * weight, 0, side * (2f + weight * 16f)));
            Apply(right ? Bone.RightForeArm : Bone.LeftForeArm,
                new Vector3(-10f - weight * (63f + 6f * beat), -side * weight * 12f, -side * weight * 8f));
            Apply(right ? Bone.RightHand : Bone.LeftHand,
                new Vector3(-weight * 8f, -side * weight * 25f, side * weight * 7f));
        }

        private AvatarMotionState ResolveState()
        {
            if (conversation == null) return AvatarMotionState.Idle;
            if (conversation.IsListening) return AvatarMotionState.Listening;
            var player = conversation.SpeechPlayer;
            if (conversation.IsSpeaking || (player != null && player.Source != null && player.Source.isPlaying))
                return AvatarMotionState.Speaking;
            if (conversation.IsTranscribing || conversation.State != ConversationState.Idle)
                return AvatarMotionState.Thinking;
            return AvatarMotionState.Idle;
        }

        private float GreetingEnvelope(float deltaTime)
        {
            if (_greetingTime < 0f) return 0f;
            _greetingTime += deltaTime;
            const float duration = 1.25f;
            if (_greetingTime >= duration)
            {
                _greetingTime = -1f;
                return 0f;
            }
            float t = _greetingTime / duration;
            return Mathf.Sin(Mathf.PI * t) * (1f - 0.55f * t);
        }

        private float Damp(float current, float target, float deltaTime) =>
            Mathf.Lerp(current, target, 1f - Mathf.Exp(-blendSpeed * deltaTime));

        private void Apply(Bone bone, Vector3 eulerOffset)
        {
            int index = (int)bone;
            Transform transform = _bones[index];
            if (transform == null) return;
            Quaternion turn = Quaternion.Euler(eulerOffset * CompanionPersonalityPreference.MotionScale);
            // Rocketbox forearms have different roll axes. Transform from presenter space at rest.
            if (presenter) turn = _axes[index] * turn * Quaternion.Inverse(_axes[index]);
            Quaternion target = _rest[index] * turn;
            transform.localRotation = Quaternion.Slerp(transform.localRotation, target, _frameBlendAlpha);
        }

        private void RestoreRestPose()
        {
            for (int i = 0; i < _bones.Length; i++)
                if (_bones[i] != null) _bones[i].localRotation = _rest[i];
            _listeningWeight = _thinkingWeight = _speakingWeight = 0f;
            _greetingTime = -1f;
        }
    }

    public enum AvatarMotionState
    {
        Idle,
        Listening,
        Thinking,
        Speaking
    }
}
