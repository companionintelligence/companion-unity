using UnityEngine;

namespace Companion.Geo.Unity
{
    /// <summary>
    /// Puts its GameObject at a latitude, longitude and height, under a <see cref="GeoSession"/>'s content root, and again
    /// whenever the floating origin moves. With <see cref="eyeLevel"/> on (a place with no known height, or heights that
    /// are not known on this device) it stays at the viewer's eye height instead, as Compass draws such places.
    /// </summary>
    public sealed class GeoAnchor : MonoBehaviour
    {
        public double latitude;
        public double longitude;
        public double heightM;

        [Tooltip("Keep the anchor at the viewer's eye height instead of its own height.")]
        public bool eyeLevel = true;

        private GeoSession _session;
        private bool _placed;

        public GeoSession Session => _session;

        /// <summary>Where the anchor is in the content root's east-up-north frame, metres (before eye level).</summary>
        public Vector3 EnuPosition { get; private set; }

        public GeoPoint Point => new GeoPoint(latitude, longitude, heightM);

        public void Attach(GeoSession session, GeoPoint point, bool atEyeLevel)
        {
            if (_session != null) _session.OriginMoved -= Place;
            _session = session;
            latitude = point.LatitudeDeg;
            longitude = point.LongitudeDeg;
            heightM = point.HeightM;
            eyeLevel = atEyeLevel;
            transform.SetParent(session.ContentRoot, false);
            session.OriginMoved += Place;
            Place();
        }

        private void OnDestroy()
        {
            if (_session != null) _session.OriginMoved -= Place;
        }

        /// <summary>Lays the anchor out again from its geodetic position.</summary>
        public void Place()
        {
            if (_session == null || !_session.Estimate.HasPosition) return;
            EnuPosition = _session.Registration.GeodeticToEnu(Point).ToVector3();
            transform.localPosition = EnuPosition;
            transform.localRotation = Quaternion.identity;
            _placed = true;
        }

        private void LateUpdate()
        {
            if (_session == null) return;
            if (!_placed)
            {
                Place();
                if (!_placed) return;
            }
            if (eyeLevel && _session.viewer != null)
            {
                // Eye level: the viewer's height in the content root's frame.
                Vector3 local = transform.localPosition;
                float eye = _session.ContentRoot.InverseTransformPoint(_session.viewer.position).y;
                if (!Mathf.Approximately(local.y, eye)) transform.localPosition = new Vector3(local.x, eye, local.z);
            }
        }
    }
}
