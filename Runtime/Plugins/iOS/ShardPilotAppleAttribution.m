#import <Foundation/Foundation.h>
#import <AdServices/AdServices.h>
#import <StoreKit/StoreKit.h>
#include <stdlib.h>
#include <string.h>

char *ShardPilotCopyAdServicesToken(void) {
    @autoreleasepool {
        if (@available(iOS 14.3, *)) {
            NSString *token = [AAAttribution attributionTokenWithError:NULL];
            const char *bytes = token.UTF8String;
            if (bytes && *bytes) return strdup(bytes);
        }
        return NULL;
    }
}

void ShardPilotFreeAdServicesToken(char *token) {
    free(token);
}

// StoreKit mirrors this update to AdAttributionKit on supporting systems.
// One writer, one dispatch. No independent second update or fallback value.
int ShardPilotUpdateConversion(int fine, int coarse, int lockWindow) {
    if (fine < 0 || fine > 63 || coarse < 1 || coarse > 3) return 0;
    if (@available(iOS 16.1, *)) {
        SKAdNetworkCoarseConversionValue value =
            coarse == 1 ? SKAdNetworkCoarseConversionValueLow :
            coarse == 2 ? SKAdNetworkCoarseConversionValueMedium : SKAdNetworkCoarseConversionValueHigh;
        [SKAdNetwork updatePostbackConversionValue:fine coarseValue:value
                                       lockWindow:lockWindow != 0 completionHandler:nil];
        return 1;
    }
    return 0;
}
