using System.Collections.Concurrent;
using System.Collections.Immutable;
using Pulumi;
using Pulumi.Fly;
using Pulumi.Testing;
using PulumiCrossCloud.Core;
using PulumiCrossCloud.Fly;

namespace PulumiCrossCloud.Provider.Tests;

public sealed class FlyFixedMachineTests
{
    [Fact]
    public async Task CreatesOnlyTheNamedMachineAndOmitsItsPrivateAddress()
    {
        var mocks = new MachineMocks();
        string? machineId = null;
        ImmutableArray<string> addresses = default;
        await Deployment.TestAsync(
            mocks,
            new TestOptions { IsPreview = false },
            () =>
            {
                IFixedMachineFactory<MachineArgs> factory = new FlyCloudResourceFactory();
                var machine = factory.CreateMachine(
                    "worker-01",
                    new MachineArgs
                    {
                        App = "workers",
                        Region = "lhr",
                        Name = "worker-01",
                        Image = "registry.fly.io/workers:v1",
                    }
                );
                Assert.Equal("worker-01", machine.Name);
                Assert.Equal(CloudProvider.Fly, machine.Provider);
                machine.Arn.Apply(value => machineId = value);
                machine.PublicAddresses.Apply(value => addresses = value);
            }
        );

        var resource = Assert.Single(mocks.Resources, r => r.Type?.StartsWith("fly:") == true);
        Assert.Equal("fly:index/machine:Machine", resource.Type);
        Assert.Contains("pulumi:providers:fly::fly-provider::", resource.Provider);
        Assert.Equal("lhr", resource.Inputs["region"]);
        Assert.Equal("workers", resource.Inputs["app"]);
        Assert.Equal("worker-01", resource.Inputs["name"]);
        Assert.Equal("registry.fly.io/workers:v1", resource.Inputs["image"]);
        Assert.Equal("worker-01-id", machineId);
        Assert.Empty(addresses);
    }

    private sealed class MachineMocks : IMocks
    {
        public ConcurrentQueue<MockResourceArgs> Resources { get; } = new();

        public Task<(string? id, object state)> NewResourceAsync(MockResourceArgs args)
        {
            Resources.Enqueue(args);
            var state = args.Inputs.ToDictionary();
            if (args.Type == "fly:index/machine:Machine")
                state["privateIp"] = "fd00::1";
            return Task.FromResult<(string?, object)>(($"{args.Name}-id", state));
        }

        public Task<object> CallAsync(MockCallArgs args) => throw new NotSupportedException();
    }
}
