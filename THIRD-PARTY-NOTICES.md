# Third-party notices

NeonSift is published under the license in [LICENSE](LICENSE); its artwork (the mark, the
icons and the images in `docs/brand/`) is under
[CC BY-NC 4.0](https://creativecommons.org/licenses/by-nc/4.0/) instead. It is built with, and
carries, the software below. Each entry names the license its publisher states for the
version NeonSift uses. The full license texts are in the app, on its About page, and in
each package. If you find something missing or wrong here, please open an issue.

Two of them are not open source: the Windows App SDK and the Windows ML runtime come
under Microsoft's license terms. The Windows ML terms are also in the app folder as
`WindowsML_LICENSE.txt`, with `WindowsML_ThirdPartyNotices.txt` for what that runtime is
itself built from.

## What NeonSift is built from

<!-- inventory:start (written by scripts/license-inventory.ps1; do not edit by hand) -->

This part is written by `scripts/license-inventory.ps1` from the packages the build
actually resolves, and CI fails when it is out of date. The app shows the same list,
with every license text, on its About page.

### In the Windows app, its engine and the web host

| Package | Version | Publisher | License |
|---|---|---|---|
| `Microsoft.AspNetCore.App.Internal.Assets` | 11.0.1 | Microsoft | MIT |
| `Microsoft.AspNetCore.Authorization` | 11.0.1 | Microsoft | MIT |
| `Microsoft.AspNetCore.Components.Forms` | 11.0.1 | Microsoft | MIT |
| `Microsoft.AspNetCore.Components.Web` | 11.0.1 | Microsoft | MIT |
| `Microsoft.AspNetCore.Components.WebView.Maui` | 11.0.0 | Microsoft | MIT |
| `Microsoft.AspNetCore.Components.WebView` | 11.0.0 | Microsoft | MIT |
| `Microsoft.AspNetCore.Components` | 11.0.1 | Microsoft | MIT |
| `Microsoft.AspNetCore.Metadata` | 11.0.1 | Microsoft | MIT |
| `Microsoft.Data.Sqlite.Core` | 11.0.1 | Microsoft | MIT |
| `Microsoft.Data.Sqlite` | 11.0.1 | Microsoft | MIT |
| `Microsoft.Extensions.AmbientMetadata.Application` | 11.1.0 | Microsoft | MIT |
| `Microsoft.Extensions.Compliance.Abstractions` | 11.1.0 | Microsoft | MIT |
| `Microsoft.Extensions.Compliance.Redaction` | 11.1.0 | Microsoft | MIT |
| `Microsoft.Extensions.Configuration.Binder` | 11.0.1 | Microsoft | MIT |
| `Microsoft.Extensions.Configuration.FileExtensions` | 11.0.0 | Microsoft | MIT |
| `Microsoft.Extensions.Configuration.Json` | 11.0.0 | Microsoft | MIT |
| `Microsoft.Extensions.Configuration` | 11.0.1 | Microsoft | MIT |
| `Microsoft.Extensions.DependencyInjection.AutoActivation` | 11.1.0 | Microsoft | MIT |
| `Microsoft.Extensions.DependencyInjection` | 11.0.1 | Microsoft | MIT |
| `Microsoft.Extensions.Diagnostics.ExceptionSummarization` | 11.1.0 | Microsoft | MIT |
| `Microsoft.Extensions.Diagnostics` | 11.0.1 | Microsoft | MIT |
| `Microsoft.Extensions.FileProviders.Composite` | 11.0.0 | Microsoft | MIT |
| `Microsoft.Extensions.FileProviders.Embedded` | 11.0.0 | Microsoft | MIT |
| `Microsoft.Extensions.FileProviders.Physical` | 11.0.0 | Microsoft | MIT |
| `Microsoft.Extensions.FileSystemGlobbing` | 11.0.0 | Microsoft | MIT |
| `Microsoft.Extensions.Http.Diagnostics` | 11.1.0 | Microsoft | MIT |
| `Microsoft.Extensions.Http.Resilience` | 11.1.0 | Microsoft | MIT |
| `Microsoft.Extensions.Localization.Abstractions` | 11.0.1 | Microsoft | MIT |
| `Microsoft.Extensions.Logging` | 11.0.0 | Microsoft | MIT |
| `Microsoft.Extensions.Options.ConfigurationExtensions` | 11.0.1 | Microsoft | MIT |
| `Microsoft.Extensions.Resilience` | 11.1.0 | Microsoft | MIT |
| `Microsoft.Extensions.ServiceDiscovery.Abstractions` | 11.1.0 | Microsoft | MIT |
| `Microsoft.Extensions.ServiceDiscovery` | 11.1.0 | Microsoft | MIT |
| `Microsoft.Extensions.Telemetry.Abstractions` | 11.1.0 | Microsoft | MIT |
| `Microsoft.Extensions.Telemetry` | 11.1.0 | Microsoft | MIT |
| `Microsoft.Extensions.Validation` | 11.0.1 | Microsoft | MIT |
| `Microsoft.Graphics.Win2D` | 1.4.0 | Microsoft | Named by address only; source is MIT |
| `Microsoft.IO.RecyclableMemoryStream` | 3.0.1 | Microsoft | MIT |
| `Microsoft.JSInterop` | 11.0.1 | Microsoft | MIT |
| `Microsoft.Maui.Controls.Core` | 11.0.0 | Microsoft | MIT |
| `Microsoft.Maui.Controls.Xaml` | 11.0.0 | Microsoft | MIT |
| `Microsoft.Maui.Controls` | 11.0.0 | Microsoft | MIT |
| `Microsoft.Maui.Core` | 11.0.0 | Microsoft | MIT |
| `Microsoft.Maui.Essentials` | 11.0.0 | Microsoft | MIT |
| `Microsoft.Maui.Graphics.Win2D.WinUI.Desktop` | 11.0.0 | Microsoft | MIT |
| `Microsoft.Maui.Graphics` | 11.0.0 | Microsoft | MIT |
| `Microsoft.ML.Tokenizers` | 3.0.0 | Microsoft | MIT |
| `Microsoft.Web.WebView2` | 1.0.4258.31 | Microsoft | Microsoft WebView2 license (BSD-style) |
| `Microsoft.Windows.AI.MachineLearning` | 2.6.93 | Microsoft | Microsoft Software License Terms (Windows ML Runtime) |
| `Microsoft.WindowsAppSDK.AI` | 2.5.5 | Microsoft | Microsoft Software License Terms (Windows App SDK) |
| `Microsoft.WindowsAppSDK.Base` | 2.0.4 | Microsoft | Microsoft Software License Terms (Windows App SDK) |
| `Microsoft.WindowsAppSDK.DWrite` | 2.1.0 | Microsoft | Microsoft Software License Terms (Windows App SDK) |
| `Microsoft.WindowsAppSDK.Foundation` | 2.3.12 | Microsoft | Microsoft Software License Terms (Windows App SDK) |
| `Microsoft.WindowsAppSDK.InteractiveExperiences` | 2.1.9 | Microsoft | Microsoft Software License Terms (Windows App SDK) |
| `Microsoft.WindowsAppSDK.ML` | 2.1.94 | Microsoft | Microsoft Software License Terms (Windows App SDK) |
| `Microsoft.WindowsAppSDK.Runtime` | 2.5.1 | Microsoft | Microsoft Software License Terms (Windows App SDK) |
| `Microsoft.WindowsAppSDK.Search` | 2.5.5 | Microsoft | Microsoft Software License Terms (Windows App SDK) |
| `Microsoft.WindowsAppSDK.Widgets` | 2.0.5 | Microsoft | Microsoft Software License Terms (Windows App SDK) |
| `Microsoft.WindowsAppSDK.WinUI` | 2.3.9 | Microsoft | Microsoft Software License Terms (Windows App SDK) |
| `Microsoft.WindowsAppSDK` | 2.5.1 | Microsoft | Microsoft Software License Terms (Windows App SDK) |
| `Net.Codecrete.QrCodeGenerator` | 3.2.1 | Manuel Bleichenbacher | MIT |
| `OpenTelemetry.Api.ProviderBuilderExtensions` | 1.22.0 | OpenTelemetry Authors | Apache-2.0 |
| `OpenTelemetry.Api` | 1.22.0 | OpenTelemetry Authors | Apache-2.0 |
| `OpenTelemetry.Exporter.OpenTelemetryProtocol` | 1.22.0 | OpenTelemetry Authors | Apache-2.0 |
| `OpenTelemetry.Extensions.Hosting` | 1.22.0 | OpenTelemetry Authors | Apache-2.0 |
| `OpenTelemetry.Instrumentation.AspNetCore` | 1.22.0 | OpenTelemetry Authors | Apache-2.0 |
| `OpenTelemetry.Instrumentation.Http` | 1.22.0 | OpenTelemetry Authors | Apache-2.0 |
| `OpenTelemetry.Instrumentation.Runtime` | 1.22.0 | OpenTelemetry Authors | Apache-2.0 |
| `OpenTelemetry` | 1.22.0 | OpenTelemetry Authors | Apache-2.0 |
| `Polly.Core` | 8.7.0 | Michael Wolfenden, App vNext | BSD-3-Clause |
| `Polly.Extensions` | 8.7.0 | Michael Wolfenden, App vNext | BSD-3-Clause |
| `Polly.RateLimiting` | 8.7.0 | Michael Wolfenden, App vNext | BSD-3-Clause |
| `runtime.win-arm64.Microsoft.DotNet.ILCompiler` | 11.0.1 | Microsoft | MIT |
| `runtime.win-x64.Microsoft.DotNet.ILCompiler` | 11.0.1 | Microsoft | MIT |
| `SQLite` | 3.53.4 | Eric Sink | Public domain |
| `SQLitePCLRaw.bundle_e_sqlite3` | 3.0.5 | Eric Sink | Apache-2.0 |
| `SQLitePCLRaw.config.e_sqlite3` | 3.0.5 | Eric Sink | Apache-2.0 |
| `SQLitePCLRaw.core` | 3.0.5 | Eric Sink | Apache-2.0 |
| `SQLitePCLRaw.provider.e_sqlite3` | 3.0.5 | Eric Sink | Apache-2.0 |
| `System.IO.Hashing` | 11.0.1 | Microsoft | MIT |
| `System.Numerics.Tensors` | 11.0.1 | Microsoft | MIT |

### Carried inside those

| Software | Version | Publisher | License | Carried by |
|---|---|---|---|---|
| .NET runtime and ASP.NET Core |  | Microsoft and the .NET Foundation | MIT | The engine, the web host and both apps |
| ONNX Runtime | 1.30.1 | Microsoft | MIT | Microsoft.Windows.AI.MachineLearning |

### In the Android app only

The Android app is built from source and is not among the downloads. It also uses the
packages above that are not specific to Windows.

| Package | Version | Publisher | License |
|---|---|---|---|
| `GoogleGson` | 2.14.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.Android.Glide.Annotations` | 5.0.7.1 | Microsoft | MIT AND BSD-2-Clause AND Apache-2.0 |
| `Xamarin.Android.Glide.DiskLruCache` | 5.0.7.1 | Microsoft | MIT AND BSD-2-Clause AND Apache-2.0 |
| `Xamarin.Android.Glide.GifDecoder` | 5.0.7.1 | Microsoft | MIT AND BSD-2-Clause AND Apache-2.0 |
| `Xamarin.Android.Glide` | 5.0.7.1 | Microsoft | MIT AND BSD-2-Clause AND Apache-2.0 |
| `Xamarin.AndroidX.Activity.Ktx` | 1.13.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Activity` | 1.13.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Annotation.Experimental` | 1.6.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Annotation.Jvm` | 1.10.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Annotation` | 1.10.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.AppCompat.AppCompatResources` | 1.7.1.4 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.AppCompat` | 1.7.1.4 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Arch.Core.Common` | 2.2.0.21 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Arch.Core.Runtime` | 2.2.0.21 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Biometric` | 1.1.0.33 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Browser` | 1.10.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.CardView` | 1.0.0.39 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Collection.Jvm` | 1.6.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Collection.Ktx` | 1.6.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Collection` | 1.6.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Compose.Runtime.Annotation.Android` | 1.11.3.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Compose.Runtime.Annotation` | 1.11.3.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Concurrent.Futures` | 1.3.0.4 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.ConstraintLayout.Core` | 1.1.1.6 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.ConstraintLayout` | 2.2.1.6 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.CoordinatorLayout` | 1.3.0.6 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Core.Core.Ktx` | 1.19.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Core.ViewTree` | 1.0.0.6 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Core` | 1.19.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Credentials` | 1.6.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.CursorAdapter` | 1.0.0.37 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.CustomView.PoolingContainer` | 1.1.0.4 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.CustomView` | 1.2.0.4 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.DrawerLayout` | 1.2.0.21 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.DynamicAnimation` | 1.1.0.6 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Emoji2.ViewsHelper` | 1.6.0.3 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Emoji2` | 1.6.0.3 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.ExifInterface` | 1.4.2.3 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Fragment.Ktx` | 1.8.9.4 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Fragment` | 1.8.9.3 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Graphics.Shapes.Android` | 1.1.0.3 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Graphics.Shapes` | 1.1.0.3 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Interpolator` | 1.0.0.37 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Lifecycle.Common.Jvm` | 2.11.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Lifecycle.Common` | 2.11.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Lifecycle.LiveData.Core.Ktx` | 2.11.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Lifecycle.LiveData.Core` | 2.11.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Lifecycle.LiveData` | 2.11.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Lifecycle.Process` | 2.11.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Lifecycle.Runtime.Android` | 2.11.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Lifecycle.Runtime.Ktx.Android` | 2.11.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Lifecycle.Runtime.Ktx` | 2.11.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Lifecycle.Runtime` | 2.11.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Lifecycle.ViewModel.Android` | 2.11.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Lifecycle.ViewModel.Ktx` | 2.11.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Lifecycle.ViewModel` | 2.11.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Lifecycle.ViewModelSavedState.Android` | 2.11.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Lifecycle.ViewModelSavedState` | 2.11.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Loader` | 1.1.0.37 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Navigation.Common.Android` | 2.9.8.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Navigation.Common` | 2.9.8.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Navigation.Fragment` | 2.9.8.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Navigation.Runtime.Android` | 2.9.8.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Navigation.Runtime` | 2.9.8.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Navigation.UI` | 2.9.8.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.NavigationEvent.Android` | 1.1.2.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.NavigationEvent` | 1.1.2.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.ProfileInstaller.ProfileInstaller` | 1.4.1.8 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.RecyclerView` | 1.4.0.6 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.ResourceInspection.Annotation` | 1.0.1.25 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.SavedState.SavedState.Android` | 1.5.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.SavedState.SavedState.Ktx` | 1.5.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.SavedState` | 1.5.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Security.SecurityCrypto` | 1.1.0.4-alpha07 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.SlidingPaneLayout` | 1.2.0.25 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Startup.StartupRuntime` | 1.2.0.8 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.SwipeRefreshLayout` | 1.2.0.3 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Tracing.Tracing.Android` | 1.3.0.4 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Tracing.Tracing` | 1.3.0.4 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Transition` | 1.7.0.2 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.VectorDrawable.Animated` | 1.2.0.11 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.VectorDrawable` | 1.2.0.11 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.VersionedParcelable` | 1.2.1.6 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.ViewPager` | 1.1.0.7 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.ViewPager2` | 1.1.0.11 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Window.WindowCore.Jvm` | 1.5.1.3 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Window.WindowCore` | 1.5.1.3 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.AndroidX.Window` | 1.5.1.3 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.Google.Android.Material` | 1.14.0.5 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.Google.Code.FindBugs.JSR305` | 3.0.2.24 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.Google.Crypto.Tink.Android` | 1.22.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.Google.ErrorProne.Annotations` | 2.50.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.Google.Guava.ListenableFuture` | 1.0.0.32 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.Jetbrains.Annotations` | 26.1.0.2 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.JSpecify` | 1.0.0.7 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.Kotlin.StdLib` | 2.4.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.KotlinX.AtomicFU.Jvm` | 0.33.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.KotlinX.AtomicFU` | 0.33.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.KotlinX.Coroutines.Android` | 1.11.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.KotlinX.Coroutines.Core.Jvm` | 1.11.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.KotlinX.Coroutines.Core` | 1.11.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.KotlinX.Serialization.Core.Jvm` | 1.11.0.1 | Microsoft | MIT AND Apache-2.0 |
| `Xamarin.KotlinX.Serialization.Core` | 1.11.0.1 | Microsoft | MIT AND Apache-2.0 |

### Used to build and test only

None of these is part of what is installed.

| Package | Version | License |
|---|---|---|
| `AngleSharp` | 1.11.3 | MIT |
| `AngleSharp.Css` | 1.6.1 | MIT |
| `AngleSharp.Diffing` | 1.1.1 | MIT |
| `Aspire.Hosting` | 17.0.2 | MIT |
| `Aspire.Hosting.AppHost` | 17.0.2 | MIT |
| `Aspire.Hosting.Dotnet` | 17.0.2 | MIT |
| `AspNetCore.HealthChecks.Uris` | 9.0.0 | Apache-2.0 |
| `BenchmarkDotNet` | 0.15.8 | MIT |
| `BenchmarkDotNet.Annotations` | 0.15.8 | MIT |
| `bunit` | 2.16.3 | MIT |
| `CommandLineParser` | 2.9.1 | License file in the package |
| `Fractions` | 7.3.0 | License file in the package |
| `Gee.External.Capstone` | 2.3.0 | MIT |
| `Google.Protobuf` | 3.36.1 | BSD-3-Clause |
| `Grpc.AspNetCore` | 2.83.0 | Apache-2.0 |
| `Grpc.AspNetCore.Server` | 2.83.0 | Apache-2.0 |
| `Grpc.AspNetCore.Server.ClientFactory` | 2.83.0 | Apache-2.0 |
| `Grpc.Core.Api` | 2.83.0 | Apache-2.0 |
| `Grpc.Net.Client` | 2.83.0 | Apache-2.0 |
| `Grpc.Net.ClientFactory` | 2.83.0 | Apache-2.0 |
| `Grpc.Net.Common` | 2.83.0 | Apache-2.0 |
| `Grpc.Tools` | 2.83.0 | Apache-2.0 |
| `Hex1b` | 0.173.0 | MIT |
| `Iced` | 1.21.0 | MIT |
| `KubernetesClient` | 19.0.2 | Apache-2.0 |
| `MessagePack` | 2.5.307 | MIT |
| `MessagePack.Annotations` | 2.5.307 | MIT |
| `Microsoft.ApplicationInsights` | 2.23.0 | MIT |
| `Microsoft.AspNetCore.Components.Analyzers` | 11.0.1 | MIT |
| `Microsoft.AspNetCore.Components.Authorization` | 11.0.1 | MIT |
| `Microsoft.AspNetCore.Components.WebAssembly` | 11.0.1 | MIT |
| `Microsoft.AspNetCore.Components.WebAssembly.Authentication` | 11.0.1 | MIT |
| `Microsoft.AspNetCore.Mvc.Testing` | 11.0.1 | MIT |
| `Microsoft.AspNetCore.TestHost` | 11.0.1 | MIT |
| `Microsoft.Bcl.AsyncInterfaces` | 6.0.0 | MIT |
| `Microsoft.CodeAnalysis.Analyzers` | 3.11.0 | MIT |
| `Microsoft.CodeAnalysis.Common` | 4.14.0 | MIT |
| `Microsoft.CodeAnalysis.CSharp` | 4.14.0 | MIT |
| `Microsoft.Diagnostics.NETCore.Client` | 0.2.510501 | MIT |
| `Microsoft.Diagnostics.Runtime` | 3.1.512801 | MIT |
| `Microsoft.Diagnostics.Tracing.TraceEvent` | 3.1.21 | MIT |
| `Microsoft.DotNet.ILCompiler` | 11.0.1 | MIT |
| `Microsoft.DotNet.PlatformAbstractions` | 3.1.6 | License file in the package |
| `Microsoft.Extensions.AI.Abstractions` | 10.5.2 | MIT |
| `Microsoft.Extensions.Caching.Memory` | 11.0.1 | MIT |
| `Microsoft.Extensions.Configuration` | 11.0.0 | MIT |
| `Microsoft.Extensions.Configuration.Binder` | 11.0.0 | MIT |
| `Microsoft.Extensions.Configuration.CommandLine` | 11.0.0 | MIT |
| `Microsoft.Extensions.Configuration.CommandLine` | 11.0.1 | MIT |
| `Microsoft.Extensions.Configuration.EnvironmentVariables` | 11.0.0 | MIT |
| `Microsoft.Extensions.Configuration.EnvironmentVariables` | 11.0.1 | MIT |
| `Microsoft.Extensions.Configuration.FileExtensions` | 11.0.1 | MIT |
| `Microsoft.Extensions.Configuration.Json` | 11.0.1 | MIT |
| `Microsoft.Extensions.Configuration.UserSecrets` | 11.0.0 | MIT |
| `Microsoft.Extensions.Configuration.UserSecrets` | 11.0.1 | MIT |
| `Microsoft.Extensions.DependencyInjection` | 11.0.0 | MIT |
| `Microsoft.Extensions.DependencyModel` | 11.0.1 | MIT |
| `Microsoft.Extensions.Diagnostics` | 11.0.0 | MIT |
| `Microsoft.Extensions.Diagnostics.HealthChecks` | 11.0.0 | MIT |
| `Microsoft.Extensions.Diagnostics.HealthChecks.Abstractions` | 11.0.0 | MIT |
| `Microsoft.Extensions.Features` | 11.0.1 | MIT |
| `Microsoft.Extensions.FileProviders.Physical` | 11.0.1 | MIT |
| `Microsoft.Extensions.FileSystemGlobbing` | 11.0.1 | MIT |
| `Microsoft.Extensions.Hosting` | 11.0.1 | MIT |
| `Microsoft.Extensions.Hosting` | 11.0.0 | MIT |
| `Microsoft.Extensions.Http` | 11.0.0 | MIT |
| `Microsoft.Extensions.Http` | 11.0.1 | MIT |
| `Microsoft.Extensions.Logging` | 11.0.1 | MIT |
| `Microsoft.Extensions.Logging.Configuration` | 11.0.0 | MIT |
| `Microsoft.Extensions.Logging.Configuration` | 11.0.1 | MIT |
| `Microsoft.Extensions.Logging.Console` | 11.0.0 | MIT |
| `Microsoft.Extensions.Logging.Console` | 11.0.1 | MIT |
| `Microsoft.Extensions.Logging.Debug` | 11.0.0 | MIT |
| `Microsoft.Extensions.Logging.Debug` | 11.0.1 | MIT |
| `Microsoft.Extensions.Logging.EventLog` | 11.0.0 | MIT |
| `Microsoft.Extensions.Logging.EventLog` | 11.0.1 | MIT |
| `Microsoft.Extensions.Logging.EventSource` | 11.0.0 | MIT |
| `Microsoft.Extensions.Logging.EventSource` | 11.0.1 | MIT |
| `Microsoft.Extensions.ObjectPool` | 11.0.1 | MIT |
| `Microsoft.Extensions.Options.ConfigurationExtensions` | 11.0.0 | MIT |
| `Microsoft.JSInterop.WebAssembly` | 11.0.1 | MIT |
| `Microsoft.Maui.Controls.Build.Tasks` | 11.0.0 | MIT |
| `Microsoft.Maui.Resizetizer` | 11.0.0 | MIT |
| `Microsoft.NET.ILLink.Tasks` | 11.0.1 | MIT |
| `Microsoft.NET.StringTools` | 18.4.0 | MIT |
| `Microsoft.Testing.Extensions.Telemetry` | 2.5.3 | MIT |
| `Microsoft.Testing.Extensions.TrxReport.Abstractions` | 2.5.3 | MIT |
| `Microsoft.Testing.Platform` | 2.5.3 | MIT |
| `Microsoft.Testing.Platform.MSBuild` | 2.5.3 | MIT |
| `Microsoft.VisualStudio.Threading.Only` | 17.14.15 | MIT |
| `Microsoft.VisualStudio.Validation` | 17.13.22 | MIT |
| `Microsoft.Win32.Registry` | 5.0.0 | MIT |
| `Microsoft.Win32.SystemEvents` | 6.0.0 | MIT |
| `Microsoft.Windows.CsWin32` | 0.3.382 | MIT |
| `Microsoft.Windows.SDK.BuildTools` | 10.0.28000.2705 | https://aka.ms/WinSDKLicenseURL |
| `Microsoft.Windows.SDK.BuildTools` | 10.0.26100.4654 | https://aka.ms/WinSDKLicenseURL |
| `Microsoft.Windows.SDK.BuildTools.MSIX` | 1.7.251221100 | License file in the package |
| `Microsoft.Windows.SDK.BuildTools.WinApp` | 0.7.1 | MIT |
| `Microsoft.Windows.SDK.Win32Docs` | 0.1.42-alpha | https://aka.ms/WinSDKLicenseURL |
| `Microsoft.Windows.SDK.Win32Metadata` | 71.0.45-preview | License file in the package |
| `Microsoft.Windows.WDK.Win32Metadata` | 0.13.25-experimental | License file in the package |
| `ModelContextProtocol` | 1.4.1 | Apache-2.0 |
| `ModelContextProtocol.Core` | 1.4.1 | Apache-2.0 |
| `Nerdbank.MessagePack` | 1.2.4 | MIT |
| `Nerdbank.Streams` | 2.13.16 | MIT |
| `Newtonsoft.Json` | 13.0.4 | MIT |
| `Perfolizer` | 0.6.1 | MIT |
| `PolyType` | 1.3.1 | MIT |
| `Pragmastat` | 3.2.4 | MIT |
| `QRCoder` | 1.8.0 | MIT |
| `Semver` | 3.0.0 | MIT |
| `StreamJsonRpc` | 2.25.29 | MIT |
| `System.CodeDom` | 9.0.5 | MIT |
| `System.Diagnostics.EventLog` | 11.0.0 | MIT |
| `System.Diagnostics.EventLog` | 11.0.1 | MIT |
| `System.Drawing.Common` | 6.0.0 | MIT |
| `System.Management` | 9.0.5 | MIT |
| `System.Security.AccessControl` | 6.0.1 | MIT |
| `System.Threading.RateLimiting` | 8.0.0 | MIT |
| `WiX Toolset build tools (make the installer; not part of what it installs)` | 5.0.2 | MS-RL |
| `xunit.analyzers` | 2.4.0 | Apache-2.0 |
| `xunit.v3` | 4.0.4 | Apache-2.0 |
| `xunit.v3.assert` | 4.0.4 | Apache-2.0 |
| `xunit.v3.common` | 4.0.4 | Apache-2.0 |
| `xunit.v3.core.mtp-v2` | 4.0.4 | Apache-2.0 |
| `xunit.v3.extensibility.core` | 4.0.4 | Apache-2.0 |
| `xunit.v3.mtp-v2` | 4.0.4 | Apache-2.0 |
| `xunit.v3.runner.common` | 4.0.4 | Apache-2.0 |
| `xunit.v3.runner.inproc.console` | 4.0.4 | Apache-2.0 |
| `YamlDotNet` | 18.1.2 | MIT |

<!-- inventory:end -->

## Not shipped: the Snapdragon NPU's software

NeonSift does not contain Qualcomm's software for the NPU. On a Snapdragon PC the
**Engine** screen offers to set the NPU up and says where Qualcomm's license is; only
when the person at the computer chooses to does NeonSift ask Windows to install it, and
that choice is their agreement to use it under Qualcomm's license. Windows downloads it
from Microsoft, keeps one copy for every app on the machine and updates it.

| Software | From | License |
|---|---|---|
| QNN execution provider (`QNNExecutionProvider`) and the Qualcomm AI Runtime libraries with it | Qualcomm Technologies, Inc., delivered by Windows ML's provider catalog | Qualcomm's own license. Proprietary. Microsoft's [Windows ML third-party notices](https://learn.microsoft.com/windows/ai/new-windows-ml/third-party-notices) say where its text is: the LICENSE.pdf inside Qualcomm's Neural Processing SDK download |

## Not shipped: the search model

NeonSift does not contain the search model. The engine downloads it when the person at
the computer asks for it on the Engine screen, which names the model, its license and
where it comes from first; or a person adds it by hand (see the
[user guide](docs/USER_GUIDE.md#search-and-the-search-model)):

| Files | From | License |
|---|---|---|
| SigLIP2 base patch16-224, ONNX export (`siglip2-onnx-float.zip`, release v0.70.0) | Google (the model); Qualcomm AI Hub (the export), from its public storage | Apache 2.0 for the model. [Qualcomm AI Hub's page for it](https://aihub.qualcomm.com/models/siglip2) lists the same license and states no separate terms for the export |
| `tokenizer.model` | `google/siglip2-base-patch16-224` on Hugging Face | Apache 2.0 |
