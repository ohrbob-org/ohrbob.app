using System;
using System.Threading;
using System.Threading.Tasks;
using Android;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Android.Widget;
using AndroidX.Activity;
using AndroidX.Camera.Core;
using AndroidX.Camera.Lifecycle;
using AndroidX.Camera.View;
using AndroidX.Core.Content;
using Java.Util.Concurrent;
using Ohrbob.App.Services;

namespace Ohrbob.App.Android;

public sealed class AndroidQrScanner : IQrScanner
{
    public const int RequestCode = 4242;
    private static TaskCompletionSource<string?>? _pending;
    private readonly Context _context;

    public AndroidQrScanner(Context context) => _context = context.ApplicationContext ?? context;

    public bool IsAvailable =>
        _context.PackageManager?.HasSystemFeature(PackageManager.FeatureCameraAny) == true;

    public Task<string?> ScanAsync(CancellationToken cancellationToken = default)
    {
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending = tcs;
        try
        {
            var intent = new Intent(_context, typeof(QrScannerActivity));
            intent.AddFlags(global::Android.Content.ActivityFlags.NewTask);
            _context.StartActivity(intent);
            cancellationToken.Register(() => QrScannerActivity.Current?.Finish());
        }
        catch (Exception)
        {
            _pending = null;
            tcs.TrySetResult(null);
        }

        return tcs.Task;
    }

    internal static void HandleActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        // ActivityResult handling is no longer strictly bound to RequestCode if we launch as NewTask,
        // but we'll leave this empty or accept calls from QrScannerActivity itself.
    }

    internal static void Complete(string? text)
    {
        var tcs = _pending;
        _pending = null;
        tcs?.TrySetResult(text);
    }
}

[Activity(Label = "Scan QR code", Theme = "@style/MyTheme.NoActionBar", Exported = false)]
public sealed class QrScannerActivity : ComponentActivity, ImageAnalysis.IAnalyzer
{
    private const int PermissionRequest = 1;

    private PreviewView? _preview;
    private ProcessCameraProvider? _cameraProvider;
    private ImageAnalysis? _analysis;
    private IExecutorService? _analysisExecutor;
    private bool _bound;
    private bool _decoded;

    public static QrScannerActivity? Current { get; private set; }

    public global::Android.Util.Size? DefaultTargetResolution => null;

    public int TargetCoordinateSystem => ImageAnalysis.CoordinateSystemOriginal;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Current = this;

        BuildUi();
        if (CheckSelfPermission(Manifest.Permission.Camera) != Permission.Granted)
            RequestPermissions(new[] { Manifest.Permission.Camera }, PermissionRequest);
        else
            StartCamera();
    }

    private void BuildUi()
    {
        var root = new FrameLayout(this);
        _preview = new PreviewView(this);
        _preview.SetScaleType(PreviewView.ScaleType.FillCenter);
        _preview.SetImplementationMode(PreviewView.ImplementationMode.Compatible);
        root.AddView(_preview, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));

        var cancel = new Button(this) { Text = "Cancel" };
        cancel.Click += (_, _) =>
        {
            AndroidQrScanner.Complete(null);
            Finish();
        };
        var parameters = new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
        {
            Gravity = GravityFlags.Bottom | GravityFlags.CenterHorizontal
        };
        parameters.BottomMargin = 48;
        root.AddView(cancel, parameters);
        SetContentView(root);
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        if (requestCode != PermissionRequest) return;
        if (grantResults.Length == 0 || grantResults[0] != Permission.Granted)
        {
            AndroidQrScanner.Complete(null);
            Finish();
            return;
        }

        StartCamera();
    }

    private void StartCamera()
    {
        if (_bound || _preview is null)
            return;

        try
        {
            var future = ProcessCameraProvider.GetInstance(this);
            future.AddListener(new Java.Lang.Runnable(BindCamera), ContextCompat.GetMainExecutor(this));
        }
        catch (Exception)
        {
            AndroidQrScanner.Complete(null);
            Finish();
        }
    }

    private void BindCamera()
    {
        try
        {
            _cameraProvider = ProcessCameraProvider.GetInstance(this).Get() as ProcessCameraProvider;
            if (_cameraProvider is null || _preview is null)
            {
                AndroidQrScanner.Complete(null);
                Finish();
                return;
            }

            var preview = new Preview.Builder().Build();
            if (preview is null)
            {
                AndroidQrScanner.Complete(null);
                Finish();
                return;
            }

            preview.SetSurfaceProvider(ContextCompat.GetMainExecutor(this), _preview.SurfaceProvider);

            var analysisBuilder = new ImageAnalysis.Builder();
            if (analysisBuilder is null)
            {
                AndroidQrScanner.Complete(null);
                Finish();
                return;
            }

            analysisBuilder.SetBackpressureStrategy(ImageAnalysis.StrategyKeepOnlyLatest);
            var analysis = analysisBuilder.Build();
            var selector = CameraSelector.DefaultBackCamera;
            if (analysis is null || selector is null)
            {
                AndroidQrScanner.Complete(null);
                Finish();
                return;
            }

            _analysis = analysis;
            _analysisExecutor = Executors.NewSingleThreadExecutor();
            _analysis.SetAnalyzer(_analysisExecutor, this);

            _cameraProvider.UnbindAll();
            _cameraProvider.BindToLifecycle(this, selector, preview, _analysis);
            _bound = true;
        }
        catch (Exception)
        {
            AndroidQrScanner.Complete(null);
            Finish();
        }
    }

    public void Analyze(IImageProxy? image)
    {
        if (image is null)
            return;

        try
        {
            if (_decoded)
                return;

            var planes = image.GetPlanes();
            var plane = planes is { Length: > 0 } ? planes[0] : null;
            var buffer = plane?.Buffer;
            if (plane is null || buffer is null)
                return;

            var bytes = new byte[buffer.Remaining()];
            buffer.Get(bytes);
            var text = QrCodeDecoder.Decode(bytes, image.Width, image.Height, plane.RowStride);
            if (text is null)
                return;

            _decoded = true;
            RunOnUiThread(() =>
            {
                AndroidQrScanner.Complete(text);
                Finish();
            });
        }
        catch (Exception)
        {
            // A malformed frame must not kill the scanner; wait for the next one.
        }
        finally
        {
            image.Close();
        }
    }

    protected override void OnDestroy()
    {
        try
        {
            _analysis?.ClearAnalyzer();
            _analysisExecutor?.Shutdown();
            _cameraProvider?.UnbindAll();
        }
        catch (Exception)
        {
            // Camera teardown is best effort.
        }

        AndroidQrScanner.Complete(null);
        Current = null;
        base.OnDestroy();
    }
}
