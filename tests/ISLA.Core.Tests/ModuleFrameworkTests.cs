using ISLA.Core.Hosting;
using ISLA.Core.Modules;
using ISLA.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace ISLA.Core.Tests;

public sealed class ModuleFrameworkTests
{
    private sealed class CustomSampleModule : IIslaModule
    {
        private IModuleContext? _context;
        private ModulePresentationSnapshot _snapshot;

        public CustomSampleModule(string id = "custom.sample", string name = "Custom", int order = 20)
        {
            Descriptor = new ModuleDescriptor(id, name, "Sample verification module", DefaultOrder: order);
            _snapshot = ModulePresentationSnapshot.CreateReady(id, name, "Ready", "Custom Ready", "Ready details");
        }

        public int InitCount { get; private set; }
        public int ActivateCount { get; private set; }
        public int DeactivateCount { get; private set; }
        public bool ShouldThrowOnInitOrAction { get; set; }
        public ModuleDescriptor Descriptor { get; }

        public Task InitializeAsync(IModuleContext context, CancellationToken cancellationToken = default)
        {
            InitCount++;
            _context = context;
            if (ShouldThrowOnInitOrAction)
            {
                throw new InvalidOperationException("Injected init failure");
            }

            return Task.CompletedTask;
        }

        public Task ActivateAsync(CancellationToken cancellationToken = default)
        {
            ActivateCount++;
            _snapshot = ModulePresentationSnapshot.CreateReady(
                Descriptor.Id,
                Descriptor.DisplayName,
                $"Active #{ActivateCount}",
                "Active headline",
                "Active detail",
                primaryActionId: "ping",
                primaryActionLabel: "Ping");
            _context?.PublishState(_snapshot);
            return Task.CompletedTask;
        }

        public Task DeactivateAsync(CancellationToken cancellationToken = default)
        {
            DeactivateCount++;
            return Task.CompletedTask;
        }

        public async Task HandleActionAsync(string actionId, CancellationToken cancellationToken = default)
        {
            if (ShouldThrowOnInitOrAction)
            {
                throw new InvalidOperationException("Injected action failure");
            }

            if (_context is not null)
            {
                await _context.SaveSettingsJsonAsync($"{{\"lastAction\":\"{actionId}\"}}", cancellationToken);
            }

            _snapshot = ModulePresentationSnapshot.CreateReady(
                Descriptor.Id,
                Descriptor.DisplayName,
                $"Pinged ({actionId})",
                "Action succeeded",
                $"Handled {actionId}");
            _context?.PublishState(_snapshot);
        }

        public ModulePresentationSnapshot GetSnapshot() => _snapshot;
    }

    [Fact]
    public async Task RegisterActivateDeactivateAndCycleSampleModuleWithoutShellDependency()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"isla-mod-{Guid.NewGuid():N}");
        try
        {
            ServiceCollection services = new();
            services.AddIslaCore(tempRoot, LogLevel.Warning);
            services.AddSingleton<IIslaModule, SampleCompanionModule>();

            await using ServiceProvider sp = services.BuildServiceProvider();
            IslaLifecycleCoordinator lifecycle = sp.GetRequiredService<IslaLifecycleCoordinator>();
            IModuleHost host = sp.GetRequiredService<IModuleHost>();

            LifecycleSummary summary = await lifecycle.InitializeAllAsync();
            Assert.False(summary.HasFailures);
            Assert.Equal("isla.companion.status", host.ActiveModuleId);
            Assert.Equal(ModuleStateKind.Ready, host.ActiveSnapshot?.StateKind);

            // Cycle through shared states: Ready -> Loading -> Empty -> PermissionRequired -> Ready
            await host.InvokeModuleActionAsync("isla.companion.status", "cycle-preview");
            Assert.Equal(ModuleStateKind.Loading, host.ActiveSnapshot?.StateKind);

            await host.InvokeModuleActionAsync("isla.companion.status", "cycle-preview");
            Assert.Equal(ModuleStateKind.Empty, host.ActiveSnapshot?.StateKind);

            await host.InvokeModuleActionAsync("isla.companion.status", "cycle-preview");
            Assert.Equal(ModuleStateKind.PermissionRequired, host.ActiveSnapshot?.StateKind);

            await host.InvokeModuleActionAsync("isla.companion.status", "cycle-preview");
            Assert.Equal(ModuleStateKind.Ready, host.ActiveSnapshot?.StateKind);

            // Deactivate via shutdown
            await lifecycle.ShutdownAllAsync();
            Assert.Null(host.ActiveSnapshot);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task FaultingModuleIsIsolatedFromSiblingsAndRecoversOnRetry()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"isla-iso-{Guid.NewGuid():N}");
        try
        {
            CustomSampleModule faulty = new("mod.faulty", "Faulty", order: 1) { ShouldThrowOnInitOrAction = true };
            CustomSampleModule healthy = new("mod.healthy", "Healthy", order: 2);

            ServiceCollection services = new();
            services.AddIslaCore(tempRoot, LogLevel.Warning);
            services.AddSingleton<IIslaModule>(faulty);
            services.AddSingleton<IIslaModule>(healthy);

            await using ServiceProvider sp = services.BuildServiceProvider();
            IIslaEventBus bus = sp.GetRequiredService<IIslaEventBus>();
            List<ModuleFaultedEvent> faults = [];
            using IDisposable faultSub = bus.Subscribe<ModuleFaultedEvent>((e, _) =>
            {
                faults.Add(e);
                return Task.CompletedTask;
            });

            IslaLifecycleCoordinator lifecycle = sp.GetRequiredService<IslaLifecycleCoordinator>();
            IModuleHost host = sp.GetRequiredService<IModuleHost>();
            await lifecycle.InitializeAllAsync();

            ModuleRuntimeInfo faultyInfo = host.Modules.Single(m => m.Descriptor.Id == "mod.faulty");
            ModuleRuntimeInfo healthyInfo = host.Modules.Single(m => m.Descriptor.Id == "mod.healthy");

            Assert.Equal(ModuleActivationState.Faulted, faultyInfo.ActivationState);
            Assert.Equal(ModuleStateKind.Error, faultyInfo.Snapshot.StateKind);
            Assert.Equal(1, faultyInfo.ConsecutiveFailures);
            Assert.Equal(ModuleActivationState.Active, healthyInfo.ActivationState);
            Assert.Single(faults);

            // Clear the injected failure and recover cleanly via standard "retry" action
            faulty.ShouldThrowOnInitOrAction = false;
            await host.InvokeModuleActionAsync("mod.faulty", "retry");

            ModuleRuntimeInfo recoveredInfo = host.Modules.Single(m => m.Descriptor.Id == "mod.faulty");
            Assert.Equal(ModuleActivationState.Active, recoveredInfo.ActivationState);
            Assert.Equal(ModuleStateKind.Ready, recoveredInfo.Snapshot.StateKind);
            Assert.Equal(0, recoveredInfo.ConsecutiveFailures);
            Assert.Null(recoveredInfo.LastError);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task SqliteModuleSettingsPersistEnablementAndScopedJsonAcrossRestarts()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"isla-mod-db-{Guid.NewGuid():N}");
        try
        {
            // Run 1: enable, invoke action storing scoped JSON, and disable sample module
            {
                ServiceCollection services = new();
                services.AddIslaCore(tempRoot, LogLevel.Warning);
                services.AddIslaStorage();
                services.AddSingleton<IIslaModule>(new CustomSampleModule("mod.alpha", "Alpha", order: 1));
                services.AddSingleton<IIslaModule>(new CustomSampleModule("mod.beta", "Beta", order: 2));

                await using ServiceProvider sp = services.BuildServiceProvider();
                IslaLifecycleCoordinator lifecycle = sp.GetRequiredService<IslaLifecycleCoordinator>();
                IModuleHost host = sp.GetRequiredService<IModuleHost>();

                await lifecycle.InitializeAllAsync();
                await host.InvokeModuleActionAsync("mod.alpha", "sync-now");
                await host.SetModuleEnabledAsync("mod.beta", enabled: false);
                await host.MoveModuleAsync("mod.beta", -1);
                Assert.Equal(["mod.beta", "mod.alpha"], [.. host.Modules.Select(m => m.Descriptor.Id)]);

                await lifecycle.ShutdownAllAsync();
            }

            // Run 2: reload from same SQLite database path
            {
                ServiceCollection services = new();
                services.AddIslaCore(tempRoot, LogLevel.Warning);
                services.AddIslaStorage();
                services.AddSingleton<IIslaModule>(new CustomSampleModule("mod.alpha", "Alpha", order: 1));
                services.AddSingleton<IIslaModule>(new CustomSampleModule("mod.beta", "Beta", order: 2));

                await using ServiceProvider sp = services.BuildServiceProvider();
                IslaLifecycleCoordinator lifecycle = sp.GetRequiredService<IslaLifecycleCoordinator>();
                IModuleHost host = sp.GetRequiredService<IModuleHost>();
                IModuleSettingsStore store = sp.GetRequiredService<IModuleSettingsStore>();

                await lifecycle.InitializeAllAsync();

                Assert.Equal(["mod.beta", "mod.alpha"], [.. host.Modules.Select(m => m.Descriptor.Id)]);
                ModuleRuntimeInfo alpha = host.Modules.Single(m => m.Descriptor.Id == "mod.alpha");
                ModuleRuntimeInfo beta = host.Modules.Single(m => m.Descriptor.Id == "mod.beta");
                Assert.True(alpha.IsEnabled);
                Assert.Equal(ModuleActivationState.Active, alpha.ActivationState);
                Assert.False(beta.IsEnabled);
                Assert.Equal(ModuleActivationState.Deactivated, beta.ActivationState);

                ModuleSettingsRecord? alphaRecord = await store.LoadAsync("mod.alpha");
                Assert.NotNull(alphaRecord);
                Assert.Contains("sync-now", alphaRecord.SettingsJson, StringComparison.Ordinal);

                await lifecycle.ShutdownAllAsync();
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }
}
