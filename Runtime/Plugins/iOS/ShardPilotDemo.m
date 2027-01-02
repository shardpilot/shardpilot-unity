#import <SafariServices/SafariServices.h>

extern UIViewController *UnityGetGLViewController(void);
extern bool UnityIsPaused(void);
extern void UnityPause(int pause);

@interface ShardPilotDemoPresenter : NSObject <SFSafariViewControllerDelegate, UIAdaptivePresentationControllerDelegate>
@property(nonatomic, weak) SFSafariViewController *page;
@end

@implementation ShardPilotDemoPresenter
- (void)finish:(UIViewController *)page {
    if (page != self.page) return;
    self.page = nil;
    UnityPause(0);
}
- (void)safariViewControllerDidFinish:(SFSafariViewController *)controller {
    [self finish:controller];
}
- (void)presentationControllerDidDismiss:(UIPresentationController *)presentation {
    [self finish:presentation.presentedViewController];
}
@end

int ShardPilotPresentDemo(const char *address) {
    if (![NSThread isMainThread] || UnityIsPaused()) return 0;
    UIViewController *host = UnityGetGLViewController();
    if (!host.view.window || host.presentedViewController || host.isBeingDismissed) return 0;
    NSURL *url = [NSURL URLWithString:[NSString stringWithUTF8String:address]];
    if (!url) return 0;
    static ShardPilotDemoPresenter *presenter;
    if (!presenter) presenter = [ShardPilotDemoPresenter new];
    SFSafariViewController *page = [[SFSafariViewController alloc] initWithURL:url];
    page.delegate = presenter;
    page.dismissButtonStyle = SFSafariViewControllerDismissButtonStyleClose;
    presenter.page = page;
    UnityPause(1);
    [host presentViewController:page animated:YES completion:nil];
    if (!page.presentingViewController) {
        [presenter finish:page];
        return 0;
    }
    page.presentationController.delegate = presenter;
    return 1;
}
