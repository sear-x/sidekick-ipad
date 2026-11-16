// sklaunch: bring one app to the front on the iPad from the command line (over SSH).
// Usage: sklaunch [bundle-id]      default: local.sidekick.shell
// Asks the system to unlock first if the device is at the lock screen (can only work with no passcode set).
#import <Foundation/Foundation.h>
#import <dlfcn.h>
#import <mach/mach.h>

@interface FBSSystemService : NSObject
+ (instancetype)sharedService;
- (mach_port_t)createClientPort;
- (void)openApplication:(NSString *)bundleID options:(NSDictionary *)options clientPort:(mach_port_t)port withResult:(void (^)(NSError *))result;
@end

int main(int argc, char **argv) {
    @autoreleasepool {
        NSString *bid = argc > 1 ? [NSString stringWithUTF8String:argv[1]] : @"local.sidekick.shell";
        dlopen("/System/Library/PrivateFrameworks/FrontBoardServices.framework/FrontBoardServices", RTLD_NOW);
        Class cls = NSClassFromString(@"FBSSystemService");
        if (!cls) { fprintf(stderr, "sklaunch: FBSSystemService not available\n"); return 70; }
        FBSSystemService *svc = [cls sharedService];
        __block int rc = 71;   // 71 = no answer
        dispatch_semaphore_t done = dispatch_semaphore_create(0);
        [svc openApplication:bid options:@{ @"__UnlockDevice": @YES } clientPort:[svc createClientPort] withResult:^(NSError *e) {
            if (e) { fprintf(stderr, "sklaunch: %s: %s\n", bid.UTF8String, e.description.UTF8String); rc = (int)e.code ?: 1; }
            else rc = 0;
            dispatch_semaphore_signal(done);
        }];
        dispatch_semaphore_wait(done, dispatch_time(DISPATCH_TIME_NOW, 10 * NSEC_PER_SEC));
        if (rc == 71) fprintf(stderr, "sklaunch: no answer from the system within 10 s\n");
        return rc;
    }
}
