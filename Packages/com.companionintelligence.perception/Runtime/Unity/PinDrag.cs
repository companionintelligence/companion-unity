using UnityEngine;
using UnityEngine.EventSystems;

namespace Companion.Perception
{
    /// <summary>What a held pin asks for while a person moves it (<see cref="PinDrag"/>): the scanner's pins.</summary>
    public interface IPinMover
    {
        /// <summary>The pin's card was held: true lets the person drag it; false leaves it (the mover says why).</summary>
        bool BeginMove(string key, Vector2 screenPoint);

        /// <summary>The finger moved, to <paramref name="screenPoint"/> (pixels from the lower left).</summary>
        void Move(string key, Vector2 screenPoint);

        /// <summary>
        /// The finger lifted at <paramref name="screenPoint"/>. <paramref name="drop"/> is true when it dragged the pin
        /// there; false when it lifted without dragging, or the move was cut off (the pin went, or the app paused).
        /// </summary>
        void EndMove(string key, Vector2 screenPoint, bool drop);
    }

    /// <summary>
    /// Hold a pin's card to move it, on a touchscreen or with the mouse: after <see cref="HoldSeconds"/> with the finger
    /// still, the pin follows the finger, and lifting the finger drops it there. A press that lifts sooner, or wanders
    /// further than <see cref="SlopMm"/> first, stays the card's tap. Once the hold is taken, the tap that would follow
    /// is swallowed, so a dropped pin does not also open its page. It sits on the card's button, the object the press
    /// goes to: the input module sends the press, the drag and the lift there, and decides on the tap only after the
    /// lift's handlers have run (XR Interaction Toolkit's UIInputModule, as Unity's own modules).
    /// </summary>
    public sealed class PinDrag : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IBeginDragHandler, IDragHandler
    {
        /// <summary>How long a finger holds a pin before it moves, seconds.</summary>
        public const float HoldSeconds = 1f;

        /// <summary>How far a finger may wander while it holds, millimetres on the screen (a finger is never quite still).</summary>
        public const float SlopMm = 4f;

        private enum State
        {
            /// <summary>Not pressed.</summary>
            Idle,
            /// <summary>Pressed: waiting for the hold.</summary>
            Holding,
            /// <summary>Held: the pin follows the finger.</summary>
            Moving,
            /// <summary>Held, but the mover said no: the lift is not a tap either.</summary>
            Refused,
            /// <summary>Lifted or wandered before the hold: the card's own tap.</summary>
            Tap,
        }

        private State _state;
        private int _pointer;
        private float _pressedAt;
        private Vector2 _pressedPoint;
        private Vector2 _heldPoint;
        private Vector2 _point;
        private bool _dragged;

        /// <summary>The object's key in the tag book.</summary>
        public string Key { get; set; }

        /// <summary>Who moves the pin; null: holding it is a tap, as on a headset.</summary>
        public IPinMover Mover { get; set; }

        /// <summary>True while the pin follows a finger.</summary>
        public bool IsMoving => _state == State.Moving;

        /// <summary>The wander allowed, in pixels: <see cref="SlopMm"/> at the screen's density, and never less than the event system's own drag threshold.</summary>
        private static float SlopPixels
        {
            get
            {
                float dpi = Screen.dpi > 0f ? Screen.dpi : 160f;
                float threshold = EventSystem.current != null ? EventSystem.current.pixelDragThreshold : 10f;
                return Mathf.Max(threshold, SlopMm / 25.4f * dpi);
            }
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            if (_state != State.Idle || Mover == null) return;
            _state = State.Holding;
            _pointer = eventData.pointerId;
            _pressedAt = Time.unscaledTime;
            _pressedPoint = _point = eventData.position;
            _dragged = false;
        }

        private void Update()
        {
            if (_state != State.Holding || Time.unscaledTime - _pressedAt < HoldSeconds) return;
            _heldPoint = _point;
            _state = Mover != null && Mover.BeginMove(Key, _point) ? State.Moving : State.Refused;
        }

        // The input module sends these once the finger has moved past the event system's drag threshold.
        public void OnBeginDrag(PointerEventData eventData) => Follow(eventData);

        public void OnDrag(PointerEventData eventData) => Follow(eventData);

        private void Follow(PointerEventData eventData)
        {
            if (_state == State.Idle || eventData.pointerId != _pointer) return;
            _point = eventData.position;
            switch (_state)
            {
                case State.Holding:
                    if ((_point - _pressedPoint).magnitude > SlopPixels) _state = State.Tap;
                    break;
                case State.Moving:
                    if ((_point - _heldPoint).magnitude > SlopPixels) _dragged = true;
                    Mover?.Move(Key, _point);
                    break;
            }
        }

        public void OnPointerUp(PointerEventData eventData)
        {
            if (_state == State.Idle || eventData.pointerId != _pointer) return;
            _point = eventData.position;
            State was = _state;
            _state = State.Idle;
            // The hold was the gesture: the lift is not also a tap on the card.
            if (was == State.Moving || was == State.Refused) eventData.eligibleForClick = false;
            if (was == State.Moving) Mover?.EndMove(Key, _point, _dragged);
        }

        private void OnDisable()
        {
            // The pin went (its object was deleted, or a new scan began), or the app paused, while a finger held it.
            bool moving = _state == State.Moving;
            _state = State.Idle;
            if (moving) Mover?.EndMove(Key, _point, false);
        }
    }
}
