# Built in WSL with Theos (see scripts/ipad-shell.sh). Target: iPad mini 1, iOS 8.4.1, armv7.
TARGET := iphone:clang:10.3:8.0
ARCHS = armv7
THEOS_PLATFORM_DEB_COMPRESSION_TYPE = gzip
FINALPACKAGE = 1

include $(THEOS)/makefiles/common.mk

APPLICATION_NAME = Sidekick
Sidekick_FILES = main.m
Sidekick_FRAMEWORKS = UIKit Foundation CoreGraphics
Sidekick_CFLAGS = -fobjc-arc

TOOL_NAME = sklaunch skscreen
skscreen_FILES = skscreen.m
skscreen_FRAMEWORKS = Foundation
skscreen_CFLAGS = -fobjc-arc
skscreen_CODESIGN_FLAGS = -Ssklaunch.entitlements
skscreen_INSTALL_PATH = /usr/local/bin
sklaunch_FILES = sklaunch.m
sklaunch_FRAMEWORKS = Foundation
sklaunch_CFLAGS = -fobjc-arc
sklaunch_CODESIGN_FLAGS = -Ssklaunch.entitlements
sklaunch_INSTALL_PATH = /usr/local/bin

include $(THEOS_MAKE_PATH)/application.mk
include $(THEOS_MAKE_PATH)/tool.mk
