# Android exit history

The Android player compiles the bundled Java source with Android SDK Platform
30 or newer. This does not raise the minimum device version. The bridge reads
exit history only on Android 11 (API 30) or later. All exit-history capture is off by default.

For minified Android builds that use these features, keep the entry points
called from Unity in the app's custom ProGuard rules.

```
-keep class com.shardpilot.unity.ShardPilotExitHistory { public *; }
```

Test a release build on a device. Check that a new exit is reported once,
that an absent trace produces a metadata-only report, and that a launch with
both options disabled collects nothing.

## Exit summaries

Set `config.AndroidExitSummaryEnabled = true;` before initialization to send
only an exit summary for these [Android reasons](https://developer.android.com/reference/android/app/ApplicationExitInfo).
Enable crash hooks and crash reporting on both launches. This reserves Android's
[process state summary](https://developer.android.com/reference/android/app/ActivityManager#setProcessStateSummary(byte%5B%5D))
for a marker scoped to the SDK configuration. Leave the option off if another
library or your app uses that slot. Android may throttle marking. The SDK
omits descriptions, traces, player and session IDs, and breadcrumbs. Its
synthetic frame names only the category, never the Java thread or exception.

| Reason | Next eligible launch |
| --- | --- |
| 4, uncaught Java exception on any thread | Fatal `JavaCrash` on the ordinary crash path |
| 6, process terminated after an ANR | Fatal `ANR` with kind `anr`. Summary mode takes precedence over detailed ANR capture. |
| 5, native crash | Separate native capture opt-in only |
| Other reasons | No report. The shared cursor advances past the record. |

Earlier SDKs skipped reason 4. A reported freeze can resolve without an
exit, and an exception caught by the app need not terminate the process.
Neither produces the corresponding exit record. No later launch means no
delivery. Android keeps only recent exits. Only an exit marked by its own
process can produce a summary. Turning the option on cannot backfill
an unmarked launch. Forced-minor denial and crash opt-out block reporting.
An unreadable choice holds the pass. Ordinary analytics denial suppresses
earlier exits but permits later summaries. With spooling, the earlier
build can be recovered from an eligible snapshot (seven days, up to 20
entries). A privacy reset or missing snapshot can leave the build unknown.
