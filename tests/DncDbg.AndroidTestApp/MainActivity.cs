using System.Runtime.CompilerServices;
using Android.App;
using Android.Runtime;
using Android.Widget;

namespace DncDbg.AndroidTestApp;

[Application]
public class MainApplication(IntPtr handle, JniHandleOwnership ownership) : Application(handle, ownership)
{
    public override void OnCreate()
    {
        base.OnCreate();
#if DEBUG
        TargetAgentStartup.Start();
#endif
    }
}

[Activity(Label = "DNCDbg Android fixture", MainLauncher = true, Exported = true)]
public class MainActivity : Activity
{
    int count;
    TextView? counterStatus, resultStatus;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        var layout = new LinearLayout(this) { Orientation = Orientation.Vertical };
        var runtimeStatus = new TextView(this);
        counterStatus = new TextView(this);
        resultStatus = new TextView(this);
        layout.AddView(runtimeStatus);
        layout.AddView(counterStatus);
        layout.AddView(resultStatus);
        SetContentView(layout);
        Reset();
#if DEBUG
        runtimeStatus.Text = TargetAgentStartup.Status;
        TargetAgentStartup.RegisterFixture((command, token) =>
        {
            var result = new TaskCompletionSource<DncDbg.Testing.FixtureState>(TaskCreationOptions.RunContinuationsAsynchronously);
            RunOnUiThread(() =>
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    if (command == "reset") Reset();
                    else if (command == "run") Run();
                    result.SetResult(new(count, counterStatus.Text!, resultStatus.Text!));
                }
                catch (Exception error) { result.SetException(error); }
            });
            return result.Task;
        });
#else
        runtimeStatus.Text = "Application build without target debugging assets.";
#endif
    }

    protected override void OnDestroy()
    {
#if DEBUG
        if (IsFinishing) TargetAgentStartup.Stop();
#endif
        base.OnDestroy();
    }

    void Run()
    {
        count++;
        int result = ManagedScenario(count);
        counterStatus!.Text = $"Count: {count}";
        resultStatus!.Text = $"Result: {result}";
    }

    void Reset()
    {
        count = 0;
        counterStatus!.Text = "Count: 0";
        resultStatus!.Text = "Result: not run";
    }

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
    private static int ManagedScenario(int input)
    {
        int answer = PrepareScenario(input, out string message);
        return FinishScenario(answer, message); // MOBILE_BREAKPOINT: inspect input/answer, evaluate answer + 1, then continue.
    }

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
    private static int PrepareScenario(int input, out string message)
    {
        message = "android \ud83d\ude80";
        return input + 41;
    }

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
    private static int FinishScenario(int answer, string message)
    {
        GC.KeepAlive(message);
        return answer;
    }
}
