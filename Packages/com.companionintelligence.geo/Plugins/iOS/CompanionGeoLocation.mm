// Companion Geo: CoreLocation and CoreMotion for Unity on iOS.
//
// Unity's own location service gives float latitudes and no vertical accuracy, and with the Input System as the only
// input handler there is no Unity compass at all. This file gives the geo package what it needs, polled from C#
// (Runtime/Unity/Sources/IosSources.cs):
//   - CLLocationManager: double latitude and longitude, altitude, horizontal and vertical accuracy;
//   - CLHeading: the magnetic and true heading and their accuracy, for diagnostics;
//   - CMMotionManager device motion: the calibrated magnetic field in the device's axes (x right, y top, z out of the
//     screen), which the package turns into north for the AR tracking frame however the phone is held.
// Everything runs on the main thread, which is Unity's player thread on iOS.
//
// The app's Info.plist needs NSLocationWhenInUseUsageDescription. Compass's build step adds it, and includes this file
// in Compass builds only (Assets/Apps/Compass/Editor), so the other apps neither link CoreLocation nor need the key.

#import <CoreLocation/CoreLocation.h>
#import <CoreMotion/CoreMotion.h>
#import <Foundation/Foundation.h>

@interface CompanionGeoDelegate : NSObject <CLLocationManagerDelegate>
@property(nonatomic, strong) CLLocationManager *manager;
@property(nonatomic, strong) CMMotionManager *motion;
@property(nonatomic) int locationSequence;
@property(nonatomic) int headingSequence;
@property(nonatomic, strong) CLLocation *lastLocation;
@property(nonatomic, strong) CLHeading *lastHeading;
@end

@implementation CompanionGeoDelegate

- (void)locationManager:(CLLocationManager *)manager didUpdateLocations:(NSArray<CLLocation *> *)locations {
    CLLocation *last = locations.lastObject;
    if (last == nil) return;
    self.lastLocation = last;
    self.locationSequence += 1;
}

- (void)locationManager:(CLLocationManager *)manager didUpdateHeading:(CLHeading *)heading {
    self.lastHeading = heading;
    self.headingSequence += 1;
}

- (void)locationManager:(CLLocationManager *)manager didFailWithError:(NSError *)error {
    NSLog(@"[CompanionGeo] location error: %@", error.localizedDescription);
}

- (BOOL)locationManagerShouldDisplayHeadingCalibration:(CLLocationManager *)manager {
    // iOS's figure-eight prompt; the app shows its own accuracy instead of covering the view.
    return NO;
}

@end

static CompanionGeoDelegate *s_geo = nil;

extern "C" {

void CompanionGeo_Start(int wantHeading, int wantMotion) {
    if (s_geo == nil) {
        s_geo = [[CompanionGeoDelegate alloc] init];
        s_geo.manager = [[CLLocationManager alloc] init];
        s_geo.manager.delegate = s_geo;
        s_geo.manager.desiredAccuracy = kCLLocationAccuracyBest;
        s_geo.manager.distanceFilter = kCLDistanceFilterNone;
        s_geo.manager.headingFilter = 1;
        s_geo.motion = [[CMMotionManager alloc] init];
    }
    [s_geo.manager requestWhenInUseAuthorization];
    [s_geo.manager startUpdatingLocation];
    if (wantHeading && [CLLocationManager headingAvailable]) [s_geo.manager startUpdatingHeading];
    if (wantMotion && s_geo.motion.deviceMotionAvailable && !s_geo.motion.deviceMotionActive) {
        s_geo.motion.deviceMotionUpdateInterval = 1.0 / 30.0;
        // A corrected reference frame turns on the magnetometer's calibration; the frame's own yaw is not used.
        [s_geo.motion startDeviceMotionUpdatesUsingReferenceFrame:CMAttitudeReferenceFrameXArbitraryCorrectedZVertical];
    }
}

void CompanionGeo_Stop(void) {
    if (s_geo == nil) return;
    [s_geo.manager stopUpdatingLocation];
    [s_geo.manager stopUpdatingHeading];
    if (s_geo.motion.deviceMotionActive) [s_geo.motion stopDeviceMotionUpdates];
}

// CLAuthorizationStatus: 0 not determined, 1 restricted, 2 denied, 3 always, 4 when in use; -1 before Start.
int CompanionGeo_AuthorizationStatus(void) {
    if (s_geo == nil) return -1;
    return (int)s_geo.manager.authorizationStatus;
}

int CompanionGeo_LocationServicesEnabled(void) {
    return [CLLocationManager locationServicesEnabled] ? 1 : 0;
}

// Fills out[0..5] with latitude, longitude, altitude, horizontal accuracy, vertical accuracy (negative when
// unknown) and the fix's Unix time in seconds. Returns the update's sequence number, 0 when there is none yet.
int CompanionGeo_GetLocation(double *out) {
    if (s_geo == nil || s_geo.lastLocation == nil || out == NULL) return 0;
    CLLocation *l = s_geo.lastLocation;
    out[0] = l.coordinate.latitude;
    out[1] = l.coordinate.longitude;
    out[2] = l.altitude;
    out[3] = l.horizontalAccuracy;
    out[4] = l.verticalAccuracy;
    out[5] = l.timestamp.timeIntervalSince1970;
    return s_geo.locationSequence;
}

// Fills out[0..3] with the magnetic heading, the true heading (negative when invalid), the heading accuracy
// (negative when invalid) and the Unix time. Returns the update's sequence number, 0 when there is none yet.
int CompanionGeo_GetHeading(double *out) {
    if (s_geo == nil || s_geo.lastHeading == nil || out == NULL) return 0;
    CLHeading *h = s_geo.lastHeading;
    out[0] = h.magneticHeading;
    out[1] = h.trueHeading;
    out[2] = h.headingAccuracy;
    out[3] = h.timestamp.timeIntervalSince1970;
    return s_geo.headingSequence;
}

// Fills out[0..3] with the calibrated magnetic field, microtesla, in the device's axes, and its calibration accuracy
// (CMMagneticFieldCalibrationAccuracy: -1 uncalibrated, 0 low, 1 medium, 2 high). Returns 1 when there is a reading.
int CompanionGeo_GetMagneticField(double *out) {
    if (s_geo == nil || out == NULL || !s_geo.motion.deviceMotionActive) return 0;
    CMDeviceMotion *m = s_geo.motion.deviceMotion;
    if (m == nil) return 0;
    out[0] = m.magneticField.field.x;
    out[1] = m.magneticField.field.y;
    out[2] = m.magneticField.field.z;
    out[3] = (double)m.magneticField.accuracy;
    return 1;
}

}
