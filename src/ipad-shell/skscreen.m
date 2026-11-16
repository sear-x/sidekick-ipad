// skscreen: experiments with the iPad's display from the command line (over SSH).
// Usage: skscreen status        print backlight factor and brightness
//        skscreen factor <0..1> set the backlight factor (0 = backlight off), device stays awake
//        skscreen lock          lock the device (real sleep)
// (No strcmp/memcpy/atof: this SDK's armv7 libSystem stub lacks them at link time.)
#import <Foundation/Foundation.h>
#import <dlfcn.h>

int main(int argc, char **argv) {
    @autoreleasepool {
        void *bb = dlopen("/System/Library/PrivateFrameworks/BackBoardServices.framework/BackBoardServices", RTLD_NOW);
        void *gs = dlopen("/System/Library/PrivateFrameworks/GraphicsServices.framework/GraphicsServices", RTLD_NOW);
        void (*setFactor)(float, float) = bb ? dlsym(bb, "BKSHIDServicesSetBacklightFactorWithFadeDuration") : NULL;
        float (*getFactor)(void) = bb ? dlsym(bb, "BKSHIDServicesGetBacklightFactor") : NULL;
        float (*getBrightness)(void) = bb ? dlsym(bb, "BKSDisplayBrightnessGetCurrent") : NULL;
        void (*lockDevice)(void) = gs ? dlsym(gs, "GSEventLockDevice") : NULL;
        char c = argc > 1 ? argv[1][0] : 's';
        if (c == 'f' && argc > 2) {
            if (!setFactor) { fprintf(stderr, "skscreen: backlight factor call not available\n"); return 71; }
            setFactor([[NSString stringWithUTF8String:argv[2]] floatValue], 0.3f);
            usleep(600000);
        } else if (c == 'l') {
            if (!lockDevice) { fprintf(stderr, "skscreen: lock call not available\n"); return 72; }
            lockDevice();
            usleep(300000);
        }
        printf("factor: %s  brightness: %s  (calls: setFactor=%d lock=%d)\n",
               getFactor ? [[NSString stringWithFormat:@"%.2f", getFactor()] UTF8String] : "n/a",
               getBrightness ? [[NSString stringWithFormat:@"%.2f", getBrightness()] UTF8String] : "n/a",
               setFactor != NULL, lockDevice != NULL);
        return 0;
    }
}
