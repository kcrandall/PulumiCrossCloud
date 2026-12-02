using Pulumi;
using Pulumi.BetterStack;
using Pulumi.Testing;
using PulumiCrossCloud.BetterStack;
using PulumiCrossCloud.Core;

namespace PulumiCrossCloud.Provider.Tests;

public class BetterStackMachineTests
{
    [Fact]
    public async Task CreatesOneNativeServerAndExposesItsIdentityAndAddresses()
    {
        var mocks = new ServerMocks();
        string? actualId = null;
        string[]? addresses = null;
        await Deployment.TestAsync(
            mocks,
            new TestOptions { IsPreview = false },
            () =>
            {
                IFixedMachineFactory<ServerArgs> factory = new BetterStackCloudResourceFactory();
                var machine = factory.CreateMachine(
                    "web",
                    new ServerArgs
                    {
                        Name = "web-1",
                        TeamId = "t123",
                        Image = "ubuntu-26-04",
                        ServerType = "AM1",
                        SshKeys = { "deploy" },
                    }
                );
                Assert.Equal(CloudProvider.BetterStack, machine.Provider);
                machine.Arn.Apply(id => actualId = id);
                machine.PublicAddresses.Apply(ips => addresses = ips.ToArray());
            }
        );
        Assert.Equal("server-id", actualId);
        Assert.Equal(new[] { "192.0.2.1" }, addresses);
        Assert.Equal(1, mocks.ServerCount);
    }

    private sealed class ServerMocks : IMocks
    {
        public int ServerCount { get; private set; }

        public Task<(string? id, object state)> NewResourceAsync(MockResourceArgs args)
        {
            var state = args.Inputs.ToDictionary();
            if (args.Type == "betterstack:index/server:Server")
            {
                ServerCount++;
                Assert.Equal("web-1", state["name"]);
                state["ipAddresses"] = new[]
                {
                    new Dictionary<string, object> { ["ip"] = "192.0.2.1" },
                };
            }
            return Task.FromResult<(string?, object)>(("server-id", state));
        }

        public Task<object> CallAsync(MockCallArgs args) => throw new NotSupportedException();
    }
}
