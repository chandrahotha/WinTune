using WinTune.Infrastructure;
using WinTune.Services;
using WinTune.UI;
using WinTune.ViewModels;

namespace WinTune.Tests;

/// <summary>
/// Confirmation is injected so the view model can be tested without a window, and a refusal must stop the
/// operation before the engine is reached.
/// </summary>
public sealed class DialogServiceTests
{
    [Fact]
    public async Task ADeclinedConfirmationDoesNotStartTheOperation()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wintune-dialog-{Guid.NewGuid():N}");
        try
        {
            var dialogs = new FakeDialogService(confirm: false);
            var vm = new MainViewModel(ServiceContainer.Create(root), dialogs);

            await vm.RunCatalogOperationAsync("recycle-bin", "Empty the Recycle Bin?");

            Assert.Equal(1, dialogs.ConfirmCalls);
            Assert.False(vm.IsBusy);
            Assert.Empty(vm.LiveActivities);
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { }
        }
    }

    private sealed class FakeDialogService(bool confirm) : IDialogService
    {
        public int ConfirmCalls { get; private set; }

        public bool Confirm(string message, string caption, bool destructive = true)
        {
            ConfirmCalls++;
            return confirm;
        }

        public void Inform(string message, string caption) { }
        public void Warn(string message, string caption) { }
        public void Error(string message, string caption) { }
    }
}
