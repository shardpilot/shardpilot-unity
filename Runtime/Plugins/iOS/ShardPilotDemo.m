#import <SafariServices/SafariServices.h>
#import <WebKit/WebKit.h>

extern UIViewController *UnityGetGLViewController(void);
extern bool UnityIsPaused(void);
extern void UnityPause(int pause);

@interface ShardPilotDemoPanel : UIViewController <WKNavigationDelegate, SFSafariViewControllerDelegate, UIAdaptivePresentationControllerDelegate>
@property(nonatomic, copy) NSString *base;
@property(nonatomic, copy) NSString *address;
@property(nonatomic, copy) NSString *listing;
@property(nonatomic, strong) WKWebView *browser;
@property(nonatomic, strong) UIActivityIndicatorView *spinner;
@property(nonatomic, strong) UIButton *retry;
@property(nonatomic, strong) WKNavigation *pending;
@property(nonatomic) BOOL closing;
@property(nonatomic) BOOL resumed;
@end

@implementation ShardPilotDemoPanel

- (void)viewDidLoad {
    [super viewDidLoad];
    self.view.backgroundColor = [UIColor colorWithRed:15/255.0 green:20/255.0 blue:28/255.0 alpha:1];
    UIButton *button = [UIButton buttonWithType:UIButtonTypeSystem];
    if (@available(iOS 13.0, *)) {
        UIImageSymbolConfiguration *symbol = [UIImageSymbolConfiguration configurationWithPointSize:18 weight:UIImageSymbolWeightSemibold];
        [button setImage:[UIImage systemImageNamed:@"xmark" withConfiguration:symbol] forState:UIControlStateNormal];
    } else {
        [button setTitle:@"×" forState:UIControlStateNormal];
        button.titleLabel.font = [UIFont systemFontOfSize:30];
    }
    button.tintColor = UIColor.whiteColor;
    button.backgroundColor = self.view.backgroundColor;
    button.accessibilityLabel = @"Close";
    [button addTarget:self action:@selector(closeDemo) forControlEvents:UIControlEventTouchUpInside];
    self.spinner = [UIActivityIndicatorView new];
    self.spinner.color = UIColor.whiteColor;
    self.spinner.translatesAutoresizingMaskIntoConstraints = NO;
    [self.view addSubview:self.spinner];
    [self.spinner startAnimating];
    self.retry = [UIButton buttonWithType:UIButtonTypeSystem];
    if (@available(iOS 13.0, *))
        [self.retry setImage:[UIImage systemImageNamed:@"arrow.clockwise"] forState:UIControlStateNormal];
    else [self.retry setTitle:@"↻" forState:UIControlStateNormal];
    self.retry.accessibilityLabel = @"Try again";
    self.retry.tintColor = UIColor.whiteColor;
    self.retry.translatesAutoresizingMaskIntoConstraints = NO;
    self.retry.hidden = YES;
    [self.retry addTarget:self action:@selector(loadDemo) forControlEvents:UIControlEventTouchUpInside];
    [self.view addSubview:self.retry];
    [self.view addSubview:button];
    button.translatesAutoresizingMaskIntoConstraints = NO;
    UILayoutGuide *safe = self.view.safeAreaLayoutGuide;
    [NSLayoutConstraint activateConstraints:@[
        [self.spinner.centerXAnchor constraintEqualToAnchor:safe.centerXAnchor],
        [self.spinner.centerYAnchor constraintEqualToAnchor:safe.centerYAnchor],
        [self.retry.centerXAnchor constraintEqualToAnchor:safe.centerXAnchor],
        [self.retry.centerYAnchor constraintEqualToAnchor:safe.centerYAnchor],
        [self.retry.widthAnchor constraintEqualToConstant:48],
        [self.retry.heightAnchor constraintEqualToConstant:48],
        [button.leftAnchor constraintEqualToAnchor:safe.leftAnchor constant:2],
        [button.topAnchor constraintEqualToAnchor:safe.topAnchor constant:2],
        [button.widthAnchor constraintEqualToConstant:48],
        [button.heightAnchor constraintEqualToConstant:48]
    ]];
}

- (void)start {
    if (self.closing) return;
    // Navigation delegates handle documents. Also restrict network subresources.
    NSString *rules = @"[{\"trigger\":{\"url-filter\":\"^https?://\"},\"action\":{\"type\":\"block\"}},"
        "{\"trigger\":{\"url-filter\":\"^https://play\\\\.shpl\\\\.app/\",\"url-filter-is-case-sensitive\":true},"
        "\"action\":{\"type\":\"ignore-previous-rules\"}}]";
    __weak ShardPilotDemoPanel *owner = self;
    [WKContentRuleListStore.defaultStore compileContentRuleListForIdentifier:@"ShardPilotDemo1"
        encodedContentRuleList:rules completionHandler:^(WKContentRuleList *list, NSError *error) {
        ShardPilotDemoPanel *panel = owner;
        if (!panel || panel.closing) return;
        if (!list || error) { [panel fallback]; return; }
        WKWebViewConfiguration *config = [WKWebViewConfiguration new];
        config.websiteDataStore = WKWebsiteDataStore.nonPersistentDataStore;
        config.allowsInlineMediaPlayback = YES;
        [config.userContentController addContentRuleList:list];
        WKWebView *web = [[WKWebView alloc] initWithFrame:CGRectZero configuration:config];
        if (!web) { [panel fallback]; return; }
        panel.browser = web;
        web.navigationDelegate = panel;
        web.opaque = NO;
        web.backgroundColor = panel.view.backgroundColor;
        web.scrollView.backgroundColor = panel.view.backgroundColor;
        web.scrollView.contentInsetAdjustmentBehavior = UIScrollViewContentInsetAdjustmentNever;
        web.translatesAutoresizingMaskIntoConstraints = NO;
        [panel.view insertSubview:web atIndex:0];
        UILayoutGuide *safe = panel.view.safeAreaLayoutGuide;
        [NSLayoutConstraint activateConstraints:@[
            [web.topAnchor constraintEqualToAnchor:safe.topAnchor], [web.bottomAnchor constraintEqualToAnchor:panel.view.bottomAnchor],
            [web.leftAnchor constraintEqualToAnchor:safe.leftAnchor], [web.rightAnchor constraintEqualToAnchor:safe.rightAnchor]
        ]];
        [panel.view layoutIfNeeded];
        [panel loadDemo];
    }];
}

- (void)loadDemo {
    if (self.closing || self.pending) return;
    self.retry.hidden = YES;
    self.browser.hidden = YES;
    [self.spinner startAnimating];
    NSURL *url = [NSURL URLWithString:[self.address stringByAppendingString:@"&close"]];
    WKNavigation *navigation = [self.browser loadRequest:[NSURLRequest requestWithURL:url]];
    if (!navigation) { [self fallback]; return; }
    self.pending = navigation;
    __weak WKNavigation *expected = navigation;
    __weak ShardPilotDemoPanel *owner = self;
    dispatch_after(dispatch_time(DISPATCH_TIME_NOW, 20 * NSEC_PER_SEC), dispatch_get_main_queue(), ^{
        [owner failed:expected];
    });
}

- (void)failed:(WKNavigation *)nav {
    if (!nav || self.pending != nav) return;
    self.pending = nil;
    [self.browser stopLoading];
    [self.spinner stopAnimating];
    self.retry.hidden = NO;
}

- (void)webView:(WKWebView *)web decidePolicyForNavigationAction:(WKNavigationAction *)action
        decisionHandler:(void (^)(WKNavigationActionPolicy))reply {
    NSString *url = action.request.URL.absoluteString;
    BOOL live = !self.closing && web == self.browser;
    BOOL page = [url isEqual:self.base] || [url isEqual:[self.address stringByAppendingString:@"&close"]];
    BOOL child = [url isEqual:[self.base stringByAppendingString:@"/build"]] ||
        [url hasPrefix:[self.base stringByAppendingString:@"/files/"]];
    BOOL allow = live && action.targetFrame && (action.targetFrame.mainFrame ? page : child);
    reply(allow ? WKNavigationActionPolicyAllow : WKNavigationActionPolicyCancel);
    if (live && action.sourceFrame.mainFrame && action.navigationType == WKNavigationTypeLinkActivated &&
        [url isEqual:self.listing])
        [UIApplication.sharedApplication openURL:action.request.URL options:@{} completionHandler:nil];
}

// HTTP errors can commit as ordinary documents. Only the initial page
// owns native Retry. The loaded page handles its own game frame.
- (void)webView:(WKWebView *)web decidePolicyForNavigationResponse:(WKNavigationResponse *)response
        decisionHandler:(void (^)(WKNavigationResponsePolicy))reply {
    WKNavigation *pending = self.pending;
    if (web == self.browser && pending && response.isForMainFrame &&
        [response.response isKindOfClass:NSHTTPURLResponse.class] &&
        ((NSHTTPURLResponse *)response.response).statusCode != 200) {
        reply(WKNavigationResponsePolicyCancel);
        [self failed:pending];
        return;
    }
    reply(WKNavigationResponsePolicyAllow);
}

- (void)webView:(WKWebView *)web didCommitNavigation:(WKNavigation *)nav {
    if (web != self.browser || nav != self.pending) return;
    self.pending = nil;
    [self.spinner stopAnimating];
    web.hidden = NO;
}
- (void)webView:(WKWebView *)web didFailProvisionalNavigation:(WKNavigation *)nav withError:(NSError *)error {
    if (web == self.browser) [self failed:nav];
}
- (void)webView:(WKWebView *)web didFailNavigation:(WKNavigation *)nav withError:(NSError *)error {
    if (web == self.browser && error.code != NSURLErrorCancelled) [self fallback];
}
- (void)webViewWebContentProcessDidTerminate:(WKWebView *)web {
    if (web == self.browser) [self fallback];
}

- (void)detach {
    self.closing = YES;
    self.pending = nil;
    [self.spinner stopAnimating];
    self.browser.navigationDelegate = nil;
    [self.browser stopLoading];
    [self.browser removeFromSuperview];
    self.browser = nil;
}

- (void)fallback {
    if (self.closing) return;
    [self detach];
    SFSafariViewController *page = [[SFSafariViewController alloc] initWithURL:[NSURL URLWithString:self.address]];
    page.delegate = self;
    page.dismissButtonStyle = SFSafariViewControllerDismissButtonStyleClose;
    [self presentViewController:page animated:NO completion:nil];
    page.presentationController.delegate = self;
    if (!page.presentingViewController) [self closeDemo];
}

- (void)resume {
    if (self.resumed) return;
    self.resumed = YES;
    UnityPause(0);
}
- (void)closeDemo {
    [self detach];
    [self.presentingViewController dismissViewControllerAnimated:NO completion:^{ [self resume]; }];
}
- (void)viewDidDisappear:(BOOL)animated {
    [super viewDidDisappear:animated];
    if (self.isBeingDismissed || !self.presentingViewController) { [self detach]; [self resume]; }
}
- (void)safariViewControllerDidFinish:(SFSafariViewController *)controller { [self closeDemo]; }
- (void)presentationControllerDidDismiss:(UIPresentationController *)presentation { [self closeDemo]; }
@end

int ShardPilotPresentDemo(const char *address) {
    if (![NSThread isMainThread] || !address || UnityIsPaused()) return 0;
    UIViewController *host = UnityGetGLViewController();
    if (!host.view.window || host.presentedViewController || host.isBeingDismissed) return 0;
    NSString *url = [NSString stringWithUTF8String:address];
    NSString *pattern = @"\\Ahttps://play\\.shpl\\.app/[23456789abcdefghijkmnopqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ]{16}#app_store:[0-9]{1,20}\\z";
    if (!url || [url rangeOfString:pattern options:NSRegularExpressionSearch].location == NSNotFound) return 0;
    ShardPilotDemoPanel *panel = [ShardPilotDemoPanel new];
    panel.modalPresentationStyle = UIModalPresentationFullScreen;
    panel.address = url;
    panel.base = [url componentsSeparatedByString:@"#"].firstObject;
    panel.listing = [@"https://apps.apple.com/app/id" stringByAppendingString:[url componentsSeparatedByString:@":"].lastObject];
    UnityPause(1);
    [host presentViewController:panel animated:NO completion:^{ [panel start]; }];
    if (!panel.presentingViewController) { [panel resume]; return 0; }
    return 1;
}
