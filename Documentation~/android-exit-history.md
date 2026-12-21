# Android exit history

The Android player compiles the bundled Java source with Android SDK Platform
30 or newer. This does not raise the minimum device version. The bridge reads
exit history only on Android 11 (API 30) or later. Both ANR and native crash
collection remain off by default.

For minified Android builds that use these features, keep the entry points
called from Unity in the app's custom ProGuard rules.

```
-keep class com.shardpilot.unity.ShardPilotExitHistory { public *; }
```

Test a release build on a device. Check that a new exit is reported once,
that an absent trace produces a metadata-only report, and that a launch with
both options disabled collects nothing.
