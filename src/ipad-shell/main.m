// Sidekick iPad shell — PROBE STAGE.
// A full-screen web view with no status bar that shows the PC's page when the PC is reachable
// and a bundled local page when it is not. It keeps the screen awake while it is in front.
// It contains no product logic and can make nothing happen on the PC by itself.
#import <UIKit/UIKit.h>

static NSString *const kPCURL = @"http://127.0.0.1:5757/";

@interface SKViewController : UIViewController <UIWebViewDelegate>
@end

@implementation SKViewController {
    UIWebView *_web;
    BOOL _showingPC;
    BOOL _probing;
    CGFloat _awakeBrightness;   // < 0 while not resting
}

- (instancetype)init { if ((self = [super init])) _awakeBrightness = -1; return self; }

- (BOOL)prefersStatusBarHidden { return YES; }
- (BOOL)shouldAutorotate { return YES; }
- (UIInterfaceOrientationMask)supportedInterfaceOrientations { return UIInterfaceOrientationMaskAll; }

- (void)loadView {
    _web = [[UIWebView alloc] initWithFrame:[UIScreen mainScreen].bounds];
    _web.delegate = self;
    _web.backgroundColor = [UIColor blackColor];
    _web.opaque = NO;
    _web.scrollView.bounces = NO;
    _web.scrollView.scrollEnabled = NO;
    _web.autoresizingMask = UIViewAutoresizingFlexibleWidth | UIViewAutoresizingFlexibleHeight;
    _web.dataDetectorTypes = UIDataDetectorTypeNone;
    self.view = _web;
}

- (void)viewDidLoad {
    [super viewDidLoad];
    [UIDevice currentDevice].batteryMonitoringEnabled = YES;
    [[NSNotificationCenter defaultCenter] addObserver:self selector:@selector(becameActive) name:@"SKBecameActive" object:nil];
    // Plugging in or unplugging is told to the page at once (charging showed up to a minute late, when
    // only the 60 s timer reported it); the timer stays for the slow drift of the level.
    [[NSNotificationCenter defaultCenter] addObserver:self selector:@selector(reportNative) name:UIDeviceBatteryStateDidChangeNotification object:nil];
    [[NSNotificationCenter defaultCenter] addObserver:self selector:@selector(reportNative) name:UIDeviceBatteryLevelDidChangeNotification object:nil];
    [NSTimer scheduledTimerWithTimeInterval:60 target:self selector:@selector(reportNative) userInfo:nil repeats:YES];
    [self showOffline];          // something local on screen at once, whether or not the PC is there
    [self probePC];
}

// Resting = backlight at its minimum; waking restores the brightness that was set before.
- (void)rest:(BOOL)rest level:(CGFloat)level {
    UIScreen *s = [UIScreen mainScreen];
    if (rest) { if (_awakeBrightness < 0) _awakeBrightness = s.brightness; s.brightness = level; }
    else {
        // Awake: use the level the page asks for; if it asks for none, put back what was there before resting.
        if (level >= 0) s.brightness = level; else if (_awakeBrightness >= 0) s.brightness = _awakeBrightness;
        _awakeBrightness = -1;
    }
    // While resting, stop holding the screen awake: the iPad's own Auto-Lock then puts it to sleep
    // (display really off). The PC wakes it again with sklaunch when it becomes active.
    [UIApplication sharedApplication].idleTimerDisabled = !rest;
    [self reportNative];
}

// Tell the page what only native code can see: battery level, power source, backlight level.
// power: 1 = on battery, 2 = charging, 3 = full (UIDeviceBatteryState).
- (void)reportNative {
    UIDevice *d = [UIDevice currentDevice];
    NSString *js = [NSString stringWithFormat:@"window.onSidekickNative&&onSidekickNative({battery:%.2f,power:%d,brightness:%.2f,resting:%d})",
                    d.batteryLevel, (int)d.batteryState, [UIScreen mainScreen].brightness, _awakeBrightness >= 0 ? 1 : 0];
    [_web stringByEvaluatingJavaScriptFromString:js];
}

- (void)webViewDidFinishLoad:(UIWebView *)webView { [self reportNative]; }
- (void)becameActive {
    [self reportNative];   // a cable plugged or pulled while the iPad slept shows at once on waking, not on the next 60 s tick
    // The bundled offline page has no say in this: while it is showing, the device rests (dim, auto-lock allowed).
    // Without this, waking the iPad by hand with the PC away left the screen held awake until the battery ran out.
    if (!_showingPC) { [self rest:YES level:0.3]; return; }
    [_web stringByEvaluatingJavaScriptFromString:@"window.onSidekickActive&&onSidekickActive()"];
}

// Render what is on screen right now and post it to the PC as PNG, so the design can be judged from the device's own
// rendering (fonts, spacing, colours as WebKit 600 draws them). Asked for by the PC; nothing is stored on the iPad.
- (void)sendShot {
    UIView *v = self.view;
    UIGraphicsBeginImageContextWithOptions(v.bounds.size, YES, 1.0);
    [v drawViewHierarchyInRect:v.bounds afterScreenUpdates:NO];
    UIImage *img = UIGraphicsGetImageFromCurrentImageContext();
    UIGraphicsEndImageContext();
    NSData *png = UIImagePNGRepresentation(img);
    if (!png) return;
    NSMutableURLRequest *r = [NSMutableURLRequest requestWithURL:[NSURL URLWithString:[kPCURL stringByAppendingString:@"shot"]]];
    r.HTTPMethod = @"POST"; r.HTTPBody = png; [r setValue:@"image/png" forHTTPHeaderField:@"Content-Type"];
    [NSURLConnection sendAsynchronousRequest:r queue:[NSOperationQueue mainQueue] completionHandler:^(NSURLResponse *a, NSData *b, NSError *c) {}];
}

- (void)showOffline {
    [self rest:YES level:0.3];      // same level as the page's own rest screen
    _showingPC = NO;
    NSURL *u = [[NSBundle mainBundle] URLForResource:@"offline" withExtension:@"html"];
    [_web loadRequest:[NSURLRequest requestWithURL:u]];
}

// Ask the PC for its page without disturbing what is on screen; switch to it only when it answers.
- (void)probePC {
    if (_showingPC || _probing) return;
    _probing = YES;
    NSURLRequest *r = [NSURLRequest requestWithURL:[NSURL URLWithString:kPCURL]
                                       cachePolicy:NSURLRequestReloadIgnoringLocalCacheData timeoutInterval:3];
    [NSURLConnection sendAsynchronousRequest:r queue:[NSOperationQueue mainQueue]
                           completionHandler:^(NSURLResponse *resp, NSData *data, NSError *err) {
        self->_probing = NO;
        NSInteger code = [resp isKindOfClass:[NSHTTPURLResponse class]] ? [(NSHTTPURLResponse *)resp statusCode] : 0;
        if (!err && code == 200) {
            self->_showingPC = YES;
            [self->_web loadRequest:r];
        } else {
            [self performSelector:@selector(probePC) withObject:nil afterDelay:2.0];
        }
    }];
}

- (void)webView:(UIWebView *)webView didFailLoadWithError:(NSError *)error {
    if (error.code == NSURLErrorCancelled) return;
    if (_showingPC) { [self showOffline]; [self performSelector:@selector(probePC) withObject:nil afterDelay:2.0]; }
}

// The PC page asks to be replaced by the local page when it has lost the PC for good: sidekick://offline
- (BOOL)webView:(UIWebView *)webView shouldStartLoadWithRequest:(NSURLRequest *)request navigationType:(UIWebViewNavigationType)t {
    if ([request.URL.scheme isEqualToString:@"sidekick"]) {
        if ([request.URL.host isEqualToString:@"offline"]) { [self showOffline]; [self performSelector:@selector(probePC) withObject:nil afterDelay:2.0]; }
        else if ([request.URL.host isEqualToString:@"rest"]) {      // sidekick://rest?b=0.05  (backlight level while resting)
            NSString *q = request.URL.query;
            CGFloat b = [q hasPrefix:@"b="] ? [[q substringFromIndex:2] floatValue] : 0.05;
            [self rest:YES level:MAX(0.0, MIN(1.0, b))];
        }
        else if ([request.URL.host isEqualToString:@"orient"]) {    // sidekick://orient?l | p : turn the interface (for reviewing a layout from the PC)
            BOOL land = [request.URL.query hasPrefix:@"l"];
            [[UIDevice currentDevice] setValue:@(land ? UIInterfaceOrientationLandscapeRight : UIInterfaceOrientationPortrait) forKey:@"orientation"];
            [UIViewController attemptRotationToDeviceOrientation];
        }
        else if ([request.URL.host isEqualToString:@"shot"]) [self performSelector:@selector(sendShot) withObject:nil afterDelay:0.05];
        else if ([request.URL.host isEqualToString:@"wake"]) {      // sidekick://wake?b=0.6  (backlight level while awake; optional)
            NSString *q = request.URL.query;
            [self rest:NO level:[q hasPrefix:@"b="] ? MAX(0.0, MIN(1.0, [[q substringFromIndex:2] floatValue])) : -1];
        }
        return NO;
    }
    return YES;
}
@end

@interface SKAppDelegate : UIResponder <UIApplicationDelegate>
@property (nonatomic, strong) UIWindow *window;
@end

@implementation SKAppDelegate
- (BOOL)application:(UIApplication *)app didFinishLaunchingWithOptions:(NSDictionary *)opts {
    app.idleTimerDisabled = YES;
    [app setStatusBarHidden:YES withAnimation:UIStatusBarAnimationNone];
    self.window = [[UIWindow alloc] initWithFrame:[UIScreen mainScreen].bounds];
    self.window.backgroundColor = [UIColor blackColor];
    self.window.rootViewController = [SKViewController new];
    [self.window makeKeyAndVisible];
    return YES;
}
- (void)applicationDidBecomeActive:(UIApplication *)app {
    // Coming back to the front (first launch, or woken by the PC): hold the screen awake again.
    // If the PC is in fact still resting, the page says so within a second and this is undone.
    app.idleTimerDisabled = YES;
    // The page must actually say so again: it only speaks on a change, and waking the iPad by hand while the PC stays
    // locked is not a change. Without this the screen would be held awake all night.
    [[NSNotificationCenter defaultCenter] postNotificationName:@"SKBecameActive" object:nil];
}
@end

int main(int argc, char *argv[]) {
    @autoreleasepool { return UIApplicationMain(argc, argv, nil, NSStringFromClass([SKAppDelegate class])); }
}
