// Companion Keychain: where a Companion app keeps its sign-in tokens on iOS.
//
// PlayerPrefs is NSUserDefaults on iOS: a plain-text plist in the app's Library, which device and iCloud backups carry to
// other phones. Core's sign-in store keeps each session (the bearer token, a CI Portal sign-in's refresh token, the
// account's email and name) here instead (Runtime/Shared/Auth/KeychainSignInStore.cs, through IosKeychain.cs), as one
// generic-password item per app and server origin:
//   - kSecAttrService: the app's bundle id, which IosKeychain is given at start;
//   - kSecAttrAccount: the store's key, Companion.Account.<client id>.<escaped origin>.Session;
//   - kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly: readable from the first unlock after the phone starts, so a scan's
//     requests in background time still find their token, and left out of whatever restores to another phone, so a
//     backup restored there asks for sign-in again. Not synchronizable: nothing goes to iCloud Keychain.
// A setting that is a secret, such as a speech server's token, is an item too, under its PlayerPrefs key
// (SecretSettings.cs).
//
// Each Keychain call returns an OSStatus (0 is errSecSuccess). Keychain items outlive the app, so the first start of an
// install deletes what an earlier install left (CompanionKeychain_DeleteAll). CompanionKeychain_SessionKeysInDefaults lists
// the sessions an older build left in PlayerPrefs, which is NSUserDefaults on iOS, for core's start-up to move them all,
// those of servers the app no longer points at too. That read of NSUserDefaults is a required-reason API: this plug-in's
// own privacy manifest, CompanionKeychain.xcprivacy beside it, declares it (CA92.1), and Unity merges that into
// UnityFramework/PrivacyInfo.xcprivacy. Everything runs on the main thread, which is Unity's player thread on iOS.
// Ownership is spelled out with CoreFoundation calls, and the one Foundation call has its own autorelease pool, so the
// file is right with or without ARC. Unity compiles it into every product's iOS build (no define constraint: every
// product signs in) and links Security (FrameworkDependencies in the .meta).

#import <Foundation/Foundation.h>
#import <Security/Security.h>

#include <stdlib.h>
#include <string.h>

// A new query for every generic-password item under service, which the caller releases; NULL when service is missing,
// empty or not UTF-8.
static CFMutableDictionaryRef CompanionKeychain_Service(const char *service) {
    if (service == NULL || service[0] == '\0') return NULL;
    CFStringRef serviceName = CFStringCreateWithCString(kCFAllocatorDefault, service, kCFStringEncodingUTF8);
    if (serviceName == NULL) return NULL;
    CFMutableDictionaryRef query = CFDictionaryCreateMutable(kCFAllocatorDefault, 0, &kCFTypeDictionaryKeyCallBacks,
                                                             &kCFTypeDictionaryValueCallBacks);
    CFDictionarySetValue(query, kSecClass, kSecClassGenericPassword);
    CFDictionarySetValue(query, kSecAttrService, serviceName);
    CFRelease(serviceName);
    return query;
}

// A new query for the one item of account under service, which the caller releases; NULL when either is missing or not
// UTF-8, so no read, write or delete ever runs on a query that would match other items.
static CFMutableDictionaryRef CompanionKeychain_Item(const char *service, const char *account) {
    if (account == NULL || account[0] == '\0') return NULL;
    CFStringRef accountName = CFStringCreateWithCString(kCFAllocatorDefault, account, kCFStringEncodingUTF8);
    if (accountName == NULL) return NULL;
    CFMutableDictionaryRef item = CompanionKeychain_Service(service);
    if (item != NULL) CFDictionarySetValue(item, kSecAttrAccount, accountName);
    CFRelease(accountName);
    return item;
}

extern "C" {

// The value kept under account: a UTF-8 copy made with malloc, which the C# marshaller frees, or NULL. *status is
// errSecSuccess when it was read, errSecItemNotFound when nothing is kept there, and another OSStatus when the Keychain
// could not be read.
char *CompanionKeychain_Read(const char *service, const char *account, int *status) {
    CFMutableDictionaryRef query = CompanionKeychain_Item(service, account);
    if (query == NULL) {
        if (status != NULL) *status = (int)errSecParam;
        return NULL;
    }
    CFDictionarySetValue(query, kSecReturnData, kCFBooleanTrue);
    CFDictionarySetValue(query, kSecMatchLimit, kSecMatchLimitOne);
    CFTypeRef found = NULL;
    OSStatus result = SecItemCopyMatching(query, &found);
    CFRelease(query);
    char *copy = NULL;
    if (result == errSecSuccess) {
        if (found == NULL || CFGetTypeID(found) != CFDataGetTypeID()) {
            result = errSecDecode;
        } else {
            CFIndex length = CFDataGetLength((CFDataRef)found);
            copy = (char *)malloc((size_t)length + 1);
            if (copy == NULL) {
                result = errSecAllocate;
            } else {
                memcpy(copy, CFDataGetBytePtr((CFDataRef)found), (size_t)length);
                copy[length] = '\0';
            }
        }
    }
    if (found != NULL) CFRelease(found);
    if (status != NULL) *status = (int)result;
    return copy;
}

// Keeps value under account in place of what is there: readable after the first unlock, on this phone only.
int CompanionKeychain_Write(const char *service, const char *account, const char *value) {
    if (value == NULL) return (int)errSecParam;
    CFMutableDictionaryRef item = CompanionKeychain_Item(service, account);
    if (item == NULL) return (int)errSecParam;
    CFDataRef data = CFDataCreate(kCFAllocatorDefault, (const UInt8 *)value, (CFIndex)strlen(value));
    if (data == NULL) {
        CFRelease(item);
        return (int)errSecAllocate;
    }
    CFMutableDictionaryRef contents = CFDictionaryCreateMutable(kCFAllocatorDefault, 0, &kCFTypeDictionaryKeyCallBacks,
                                                                &kCFTypeDictionaryValueCallBacks);
    CFDictionarySetValue(contents, kSecValueData, data);
    CFDictionarySetValue(contents, kSecAttrAccessible, kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly);
    CFRelease(data);

    OSStatus result = SecItemUpdate(item, contents);
    if (result == errSecItemNotFound) {
        CFDictionarySetValue(item, kSecValueData, CFDictionaryGetValue(contents, kSecValueData));
        CFDictionarySetValue(item, kSecAttrAccessible, kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly);
        result = SecItemAdd(item, NULL);
    }
    CFRelease(item);
    CFRelease(contents);
    return (int)result;
}

// Deletes the item kept under account; errSecSuccess too when there was none.
int CompanionKeychain_Delete(const char *service, const char *account) {
    CFMutableDictionaryRef item = CompanionKeychain_Item(service, account);
    if (item == NULL) return (int)errSecParam;
    OSStatus result = SecItemDelete(item);
    CFRelease(item);
    return (int)(result == errSecItemNotFound ? errSecSuccess : result);
}

// Deletes every item under service whose account starts with accountPrefix, one at a time, and leaves the service's
// other items alone (another library may keep its own under the bundle id). errSecSuccess too when there were none; the
// first refusal stops it and is returned. Core's start-up calls it at the first start of an install, since Keychain
// items outlive the app: deleting and reinstalling it signs out, as when the tokens were in PlayerPrefs.
int CompanionKeychain_DeleteAll(const char *service, const char *accountPrefix) {
    if (accountPrefix == NULL || accountPrefix[0] == '\0') return (int)errSecParam;
    CFStringRef prefix = CFStringCreateWithCString(kCFAllocatorDefault, accountPrefix, kCFStringEncodingUTF8);
    if (prefix == NULL) return (int)errSecParam;
    CFMutableDictionaryRef query = CompanionKeychain_Service(service);
    if (query == NULL) {
        CFRelease(prefix);
        return (int)errSecParam;
    }
    CFDictionarySetValue(query, kSecReturnAttributes, kCFBooleanTrue);
    CFDictionarySetValue(query, kSecMatchLimit, kSecMatchLimitAll);
    CFTypeRef found = NULL;
    OSStatus result = SecItemCopyMatching(query, &found);
    CFRelease(query);
    if (result == errSecItemNotFound) {
        result = errSecSuccess;
    } else if (result == errSecSuccess) {
        if (found == NULL || CFGetTypeID(found) != CFArrayGetTypeID()) {
            result = errSecDecode;
        } else {
            CFArrayRef items = (CFArrayRef)found;
            CFIndex count = CFArrayGetCount(items);
            for (CFIndex i = 0; i < count && result == errSecSuccess; i++) {
                CFTypeRef attributes = CFArrayGetValueAtIndex(items, i);
                if (attributes == NULL || CFGetTypeID(attributes) != CFDictionaryGetTypeID()) continue;
                CFTypeRef account = CFDictionaryGetValue((CFDictionaryRef)attributes, kSecAttrAccount);
                if (account == NULL || CFGetTypeID(account) != CFStringGetTypeID() || !CFStringHasPrefix((CFStringRef)account, prefix)) continue;
                CFMutableDictionaryRef item = CompanionKeychain_Service(service);
                if (item == NULL) {
                    result = errSecParam;
                    break;
                }
                CFDictionarySetValue(item, kSecAttrAccount, account);
                OSStatus deleted = SecItemDelete(item);
                CFRelease(item);
                if (deleted != errSecSuccess && deleted != errSecItemNotFound) result = deleted;
            }
        }
    }
    if (found != NULL) CFRelease(found);
    CFRelease(prefix);
    return (int)result;
}

// The NSUserDefaults keys of the sign-in sessions kept in PlayerPrefs, Companion.Account.<client id>.<escaped origin>.Session,
// one per line: a UTF-8 copy made with malloc, which the C# marshaller frees, or NULL when there are none. Reading
// NSUserDefaults is a required-reason API (UserDefaults, CA92.1: this app's own values), declared in
// CompanionKeychain.xcprivacy.
char *CompanionKeychain_SessionKeysInDefaults(void) {
    char *copy = NULL;
    @autoreleasepool {
        NSDictionary *defaults = [[NSUserDefaults standardUserDefaults] dictionaryRepresentation];
        NSMutableArray *keys = [NSMutableArray array];
        for (id key in defaults) {
            if ([key isKindOfClass:[NSString class]] && [key hasPrefix:@"Companion.Account."] && [key hasSuffix:@".Session"]) {
                [keys addObject:key];
            }
        }
        if (keys.count > 0) {
            const char *joined = [[keys componentsJoinedByString:@"\n"] UTF8String];
            if (joined != NULL) copy = strdup(joined);
        }
    }
    return copy;
}

}
