// Companion Capture: what a scan asks of iOS itself.
//
// Background time. iOS suspends an app seconds after it leaves the foreground (the Home gesture, the screen locking, a
// long call), and Unity's player loop stops with it. A request already sent (a keyframe, the scan's model, a finalize)
// is an NSURLSession task: it can still land if the app holds a UIKit background task. ScanCapture asks for one here
// when the app pauses with a request in flight, and gives it back when the app is back (Runtime/Unity/BackgroundTask.cs).
// When the time iOS gives runs out, the expiration handler gives the task back, as iOS requires; what is left of the
// scan is then finalized at the next launch.
//
// The camera. RuntimePermissions reads AVFoundation's camera authorization and asks for it before a session opens, so a
// refused camera opens none. Unity's own Application.HasUserAuthorization answers for the camera only in a player whose
// scripts use WebCamTexture (UNITY_USES_WEBCAM in Classes/Preprocessor.h), which today only Core's PhoneTrackingFallback
// brings into the iOS players: without it, Unity would answer "refused" at every Start.
//
// Heat. DeviceStatus reads the thermal state iOS reports (NSProcessInfo.thermalState) and puts it on the scale Android's
// PowerManager uses (ThermalScale.FromIos), so a keyframe's `thermal.status` means the same on both. iOS gives no
// headroom figure, so an iPhone's keyframes carry none.
//
// UIKit and AVFoundation (FrameworkDependencies in the .meta). Unity compiles this file into Scan's iOS builds only (its
// define constraint). The functions C# calls run on the main thread, which is Unity's player thread on iOS, and iOS calls
// the background task's expiration handler there too. The camera-access completion runs on an arbitrary queue and only
// logs: anything more in it would have to go to the main queue first.

#import <AVFoundation/AVFoundation.h>
#import <UIKit/UIKit.h>

static UIBackgroundTaskIdentifier s_task = UIBackgroundTaskInvalid;

static void CompanionCapture_EndTask(void) {
    if (s_task == UIBackgroundTaskInvalid) return;
    UIBackgroundTaskIdentifier task = s_task;
    s_task = UIBackgroundTaskInvalid;
    [[UIApplication sharedApplication] endBackgroundTask:task];
}

extern "C" {

// Asks for background time; 1 when a task is held (a new one, or the one already held), 0 when iOS gives none.
int CompanionCapture_BeginBackgroundTask(const char *name) {
    if (s_task != UIBackgroundTaskInvalid) return 1;
    NSString *label = name != NULL ? [NSString stringWithUTF8String:name] : nil;
    s_task = [[UIApplication sharedApplication] beginBackgroundTaskWithName:label expirationHandler:^{
        NSLog(@"[CompanionCapture] background time ran out; what is left of the scan waits for the app");
        CompanionCapture_EndTask();
    }];
    return s_task != UIBackgroundTaskInvalid ? 1 : 0;
}

void CompanionCapture_EndBackgroundTask(void) {
    CompanionCapture_EndTask();
}

int CompanionCapture_BackgroundTaskHeld(void) {
    return s_task != UIBackgroundTaskInvalid ? 1 : 0;
}

// The app's camera authorization: 1 granted, 0 not asked yet, -1 refused (denied, or restricted by a device profile or
// Screen Time).
int CompanionCapture_CameraAuthorization(void) {
    switch ([AVCaptureDevice authorizationStatusForMediaType:AVMediaTypeVideo]) {
        case AVAuthorizationStatusAuthorized: return 1;
        case AVAuthorizationStatusNotDetermined: return 0;
        default: return -1;
    }
}

// Shows the system's camera alert when it has not been answered yet; otherwise does nothing. The app is inactive while
// the alert is up, and CompanionCapture_CameraAuthorization gives the answer once it is back.
void CompanionCapture_RequestCameraAccess(void) {
    if ([AVCaptureDevice authorizationStatusForMediaType:AVMediaTypeVideo] != AVAuthorizationStatusNotDetermined) return;
    [AVCaptureDevice requestAccessForMediaType:AVMediaTypeVideo completionHandler:^(BOOL granted) {
        NSLog(@"[CompanionCapture] camera %@", granted ? @"allowed" : @"refused");
    }];
}

// The device's thermal state: 0 nominal, 1 fair, 2 serious, 3 critical (NSProcessInfoThermalState). Reading it is cheap,
// and DeviceStatus reads it at most every ten seconds.
int CompanionCapture_ThermalState(void) {
    switch ([[NSProcessInfo processInfo] thermalState]) {
        case NSProcessInfoThermalStateNominal: return 0;
        case NSProcessInfoThermalStateFair: return 1;
        case NSProcessInfoThermalStateSerious: return 2;
        case NSProcessInfoThermalStateCritical: return 3;
        default: return -1;
    }
}

}
