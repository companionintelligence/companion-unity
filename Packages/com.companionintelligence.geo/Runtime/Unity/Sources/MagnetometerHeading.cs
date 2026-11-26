using System;
using System.Globalization;
using Companion.Geo.Heading;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Companion.Geo.Unity
{
    /// <summary>
    /// A magnetometer reading in the device's axes, turned into a yaw for the tracking frame
    /// (<see cref="HeadingMath.YawFromMagnetometer"/>): independent of how the phone is held, and of each platform's
    /// heading convention. A reading is refused when the field is much stronger or weaker than the model expects there
    /// (steel, a magnet, a car), and its error grows as the field's horizontal part shrinks.
    /// </summary>
    public sealed class MagnetometerHeading
    {
        /// <summary>A reading this far from the model's strength, as a ratio, is a disturbance.</summary>
        public const double DisturbanceRatio = 1.4;

        /// <summary>The horizontal share of the field at mid-latitudes; below it the error grows in proportion.</summary>
        private const double TypicalHorizontalFraction = 0.45;

        public string Status { get; private set; } = "no reading yet";

        public void Note(string status) => Status = status;

        public bool TryYaw(Vec3d fieldDevice, double baseSigmaDeg, in HeadingContext context, out double yawDeg, out double sigmaDeg)
        {
            yawDeg = 0;
            sigmaDeg = 0;
            double strength = fieldDevice.Length;
            if (!(strength > 0))
            {
                Status = "the magnetometer reads zero";
                return false;
            }
            if (context.ExpectedFieldMicroTesla > 0)
            {
                double ratio = strength / context.ExpectedFieldMicroTesla;
                if (ratio > DisturbanceRatio || ratio < 1 / DisturbanceRatio)
                {
                    Status = string.Format(CultureInfo.InvariantCulture,
                        "magnetic disturbance: {0:0} µT where the model expects {1:0} µT", strength, context.ExpectedFieldMicroTesla);
                    return false;
                }
            }

            yawDeg = HeadingMath.YawFromMagnetometer(context.CameraInTracking, fieldDevice, context.Screen.ToScreenRotation(),
                context.DeclinationDeg, out double horizontal);
            if (double.IsNaN(yawDeg) || horizontal < 0.05)
            {
                Status = "the field is nearly vertical here: aim at the sun or a place instead";
                return false;
            }
            sigmaDeg = baseSigmaDeg * Math.Max(1, TypicalHorizontalFraction / horizontal);
            Status = string.Format(CultureInfo.InvariantCulture, "{0:0} µT, {1:0}% horizontal, ±{2:0}°", strength, horizontal * 100, sigmaDeg);
            return true;
        }
    }

    /// <summary>
    /// North on Android from the Input System's magnetometer (Android's TYPE_MAGNETIC_FIELD, calibrated, in the device's
    /// axes: the Input System does not turn it for the screen). Android reports no accuracy through the Input System, so
    /// every reading is taken at <see cref="BaseSigmaDeg"/> and the filter and the gate do the rest.
    /// </summary>
    public sealed class InputSystemMagnetometerSource : IHeadingSource
    {
        public const double BaseSigmaDeg = 8;

        private readonly MagneticFieldSensor _sensorOverride;
        private readonly MagnetometerHeading _maths = new MagnetometerHeading();
        private MagneticFieldSensor _sensor;
        private string _status = "not started";

        public InputSystemMagnetometerSource(MagneticFieldSensor sensor = null)
        {
            _sensorOverride = sensor;
        }

        public string Name => "Magnetometer";

        public SourceState State => _sensor != null && _sensor.enabled ? SourceState.Running : SourceState.Unavailable;

        public string Status => _sensor != null ? _maths.Status : _status;

        public void Start()
        {
            _sensor = _sensorOverride ?? MagneticFieldSensor.current;
            if (_sensor == null)
            {
                _status = "this device has no magnetometer the Input System can read";
                return;
            }
            if (!_sensor.enabled) InputSystem.EnableDevice(_sensor);
            if (_sensor.samplingFrequency < 30) _sensor.samplingFrequency = 30;
        }

        public void Stop()
        {
            if (_sensor != null && _sensor.enabled) InputSystem.DisableDevice(_sensor);
            _sensor = null;
            _status = "stopped";
        }

        public bool TryGetYaw(in HeadingContext context, out double yawDeg, out double sigmaDeg)
        {
            yawDeg = 0;
            sigmaDeg = 0;
            if (_sensor == null || !_sensor.enabled) return false;
            Vector3 field = _sensor.magneticField.ReadValue();
            return _maths.TryYaw(field.ToVec3d(), BaseSigmaDeg, context, out yawDeg, out sigmaDeg);
        }
    }
}
