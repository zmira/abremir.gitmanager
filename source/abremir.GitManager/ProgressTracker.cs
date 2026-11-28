using abremir.GitManager.Models;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace abremir.GitManager;

/// <summary>
/// Modal progress dialog that runs an asynchronous operation and closes automatically on completion,
/// supporting lock-free progress updates from concurrent worker tasks.
/// </summary>
internal class ProgressTracker : Dialog
{
    private readonly ProgressBar _progressBar;
    private float _fraction;

    public ProgressTracker(CommandType commandType, Func<ProgressTracker, Task> trackerAction)
    {
        Title = RepositoryManager.ActionableCommands.Find(command => command.Type == commandType).Description;
        Width = Dim.Percent(50);
        Height = Dim.Auto();
        ShadowStyle = ShadowStyles.None;

        _progressBar = new ProgressBar
        {
            Width = Dim.Fill(),
            Height = 1,
            Fraction = 0f
        };

        Add(_progressBar);

        Initialized += async (_, _) =>
        {
            KeyBindings.Remove(Key.Esc);

            try
            {
                await trackerAction(this);
            }
            finally
            {
                App?.Invoke(app =>
                {
                    _fraction = 1f;
                    _progressBar.Fraction = 1f;
                    app.RequestStop(this);
                });
            }
        };
    }

    public float Fraction => Volatile.Read(ref _fraction);

    public void ReportProgress(float fraction)
    {
        var clamped = Math.Clamp(fraction, 0f, 1f);
        Volatile.Write(ref _fraction, clamped);
        App?.Invoke(_ => _progressBar.Fraction = clamped);
    }

    public void IncrementProgress(float delta)
    {
        float initialValue, computedValue;
        do
        {
            initialValue = Volatile.Read(ref _fraction);
            computedValue = Math.Clamp(initialValue + delta, 0f, 1f);
        }
        while (Interlocked.CompareExchange(ref _fraction, computedValue, initialValue) != initialValue);

        App?.Invoke(_ => _progressBar.Fraction = computedValue);
    }
}
