#import <Foundation/Foundation.h>
#import <UIKit/UIKit.h>
#include <string.h>

// Never follow a redirect carrying a publishable key or a verified bearer.
@interface ShardPilotPauseDelegate : NSObject <NSURLSessionTaskDelegate>
@end

@implementation ShardPilotPauseDelegate
- (void)URLSession:(NSURLSession *)session task:(NSURLSessionTask *)task
    willPerformHTTPRedirection:(NSHTTPURLResponse *)response
    newRequest:(NSURLRequest *)request completionHandler:(void (^)(NSURLRequest *))completion {
    completion(nil);
}
@end

// Invoked on the delivery worker. Only UIKit's background assertion runs
// on the main queue. A completed request never waits on the Unity run loop.
char *ShardPilotPausePost(const char *url, const char *bearer, const char *identity,
                          const void *body, int size, int gzip, int timeoutMs) {
    @autoreleasepool {
        NSURL *endpoint = [NSURL URLWithString:[NSString stringWithUTF8String:url]];
        if (!endpoint || [NSThread isMainThread]) return NULL;
        NSMutableURLRequest *request = [NSMutableURLRequest requestWithURL:endpoint];
        request.HTTPMethod = @"POST";
        request.HTTPBody = [NSData dataWithBytes:body length:size];
        request.HTTPShouldHandleCookies = NO;
        [request setValue:@"application/json" forHTTPHeaderField:@"Content-Type"];
        [request setValue:[@"Bearer " stringByAppendingString:[NSString stringWithUTF8String:bearer]]
            forHTTPHeaderField:@"Authorization"];
        [request setValue:[NSString stringWithUTF8String:identity] forHTTPHeaderField:@"X-ShardPilot-SDK"];
        if (gzip) [request setValue:@"gzip" forHTTPHeaderField:@"Content-Encoding"];

        NSURLSessionConfiguration *configuration = [NSURLSessionConfiguration ephemeralSessionConfiguration];
        configuration.URLCredentialStorage = nil;
        configuration.timeoutIntervalForResource = timeoutMs / 1000.0;
        NSURLSession *session = [NSURLSession sessionWithConfiguration:configuration
            delegate:[ShardPilotPauseDelegate new] delegateQueue:nil];
        dispatch_semaphore_t done = dispatch_semaphore_create(0);
        __block NSString *reply = nil;
        __block UIBackgroundTaskIdentifier assertion = UIBackgroundTaskInvalid;
        void (^finish)(void) = ^{
            if (assertion != UIBackgroundTaskInvalid) {
                [UIApplication.sharedApplication endBackgroundTask:assertion];
                assertion = UIBackgroundTaskInvalid;
            }
        };
        NSURLSessionDataTask *task = [session dataTaskWithRequest:request
            completionHandler:^(NSData *data, NSURLResponse *response, NSError *error) {
                if (!error && [response isKindOfClass:NSHTTPURLResponse.class]) {
                    NSHTTPURLResponse *http = (NSHTTPURLResponse *)response;
                    NSString *text = [[NSString alloc] initWithData:data encoding:NSUTF8StringEncoding];
                    NSString *retry = [http valueForHTTPHeaderField:@"Retry-After"] ?: @"";
                    if (text) reply = [NSString stringWithFormat:@"%ld\n%@\n%@",
                        (long)http.statusCode, retry, text];
                }
                dispatch_semaphore_signal(done);
            }];
        [task resume];
        dispatch_async(dispatch_get_main_queue(), ^{
            if (task.state != NSURLSessionTaskStateRunning) return;
            assertion = [UIApplication.sharedApplication beginBackgroundTaskWithName:@"ShardPilot upload"
                expirationHandler:^{
                    [task cancel];
                    finish();
                }];
        });
        long timedOut = dispatch_semaphore_wait(done,
            dispatch_time(DISPATCH_TIME_NOW, (int64_t)timeoutMs * NSEC_PER_MSEC));
        [session invalidateAndCancel];
        dispatch_async(dispatch_get_main_queue(), finish);
        return !timedOut && reply ? strdup(reply.UTF8String) : NULL;
    }
}
