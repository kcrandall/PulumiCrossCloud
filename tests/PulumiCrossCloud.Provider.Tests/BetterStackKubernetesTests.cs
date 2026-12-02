using System.Collections.Concurrent;
using System.Text.Json;
using Pulumi;
using Pulumi.Testing;
using PulumiCrossCloud.BetterStack;
using PulumiCrossCloud.Core;
using PulumiCrossCloud.Koyeb;

namespace PulumiCrossCloud.Provider.Tests;

public sealed class BetterStackKubernetesTests
{
    private const string DeploymentType = "kubernetes:apps/v1:Deployment";
    private const string ServiceType = "kubernetes:core/v1:Service";
    private const string AutoscalerType = "kubernetes:autoscaling/v2:HorizontalPodAutoscaler";

    [Fact]
    public async Task HttpServiceRoutesPort80ToItsContainerOn8080()
    {
        var mocks = await BuildCompute(compute => compute.MinCount = compute.MaxCount = 1);
        var deployment = mocks.Inputs(DeploymentType);
        var template = deployment.GetProperty("spec").GetProperty("template");
        var pod = template.GetProperty("spec");
        var container = pod.GetProperty("containers")[0];
        Assert.Equal("registry.example.com/api:v1", container.GetProperty("image").GetString());
        Assert.Equal(
            8080,
            container.GetProperty("ports")[0].GetProperty("containerPort").GetInt32()
        );
        Assert.Equal(
            "pull-secret",
            pod.GetProperty("imagePullSecrets")[0].GetProperty("name").GetString()
        );

        var service = mocks.Inputs(ServiceType).GetProperty("spec");
        Assert.Equal("LoadBalancer", service.GetProperty("type").GetString());
        var port = service.GetProperty("ports")[0];
        Assert.Equal(80, port.GetProperty("port").GetInt32());
        Assert.Equal(8080, port.GetProperty("targetPort").GetInt32());
        var labels = template.GetProperty("metadata").GetProperty("labels");
        var selector = service.GetProperty("selector").EnumerateObject().ToArray();
        Assert.NotEmpty(selector);
        Assert.All(
            selector,
            field =>
                Assert.Equal(field.Value.GetString(), labels.GetProperty(field.Name).GetString())
        );
        Assert.DoesNotContain(mocks.Resources, r => r.Type == AutoscalerType);
    }

    [Fact]
    public async Task WorkerScalesItsDeploymentWithoutCreatingAService()
    {
        var mocks = await BuildCompute(compute =>
        {
            compute.PortForwardings = [];
            compute.MinCount = 2;
            compute.MaxCount = 5;
        });

        Assert.Equal(
            2,
            mocks.Inputs(DeploymentType).GetProperty("spec").GetProperty("replicas").GetInt32()
        );
        Assert.DoesNotContain(mocks.Resources, r => r.Type == ServiceType);
        var autoscaler = mocks.Inputs(AutoscalerType).GetProperty("spec");
        Assert.Equal(2, autoscaler.GetProperty("minReplicas").GetInt32());
        Assert.Equal(5, autoscaler.GetProperty("maxReplicas").GetInt32());
        var target = autoscaler.GetProperty("scaleTargetRef");
        Assert.Equal("Deployment", target.GetProperty("kind").GetString());
        Assert.Equal("api-deployment-generated", target.GetProperty("name").GetString());
    }

    [Fact]
    public async Task ChoosesHttpsApplicationPortWhenUdpIsListedFirst()
    {
        var mocks = await BuildCompute(compute =>
        {
            compute.PortForwardings =
            [
                new() { ContainerPort = 5353, Protocol = "UDP" },
                new() { ContainerPort = 8443, Protocol = "HTTPS" },
            ];
            compute.HealthCheckConfiguration = new HealthCheckConfiguration { Path = "/ready" };
        });
        var probe = Container(mocks).GetProperty("readinessProbe").GetProperty("httpGet");
        Assert.Equal("HTTPS", probe.GetProperty("scheme").GetString());
        Assert.Equal(8443, probe.GetProperty("port").GetInt32());
    }

    [Fact]
    public async Task RequiresExplicitSecretsAndRejectsUnrepresentableAliases()
    {
        var mocks = await BuildCompute(compute =>
        {
            var secret = new KoyebSecret("database-url", "test-credential");
            Assert.Throws<NotSupportedException>(() => compute.AddRequiredSecret(secret));
            compute.AddRequiredSecret(secret, "database:url");
            Assert.Throws<ArgumentException>(() =>
                compute.AddRequiredSecret(secret, "DATABASE_ALIAS")
            );
            Assert.Equal("database:url", compute.GetConfiguration().SecretMappings[secret.Name]);
        });
        var variable = Assert.Single(Container(mocks).GetProperty("env").EnumerateArray());
        Assert.Equal("database:url", variable.GetProperty("name").GetString());
        var key = variable
            .GetProperty("valueFrom")
            .GetProperty("secretKeyRef")
            .GetProperty("key")
            .GetString()!;
        Assert.Matches("^[a-f0-9]{64}$", key);
        Assert.True(
            mocks.Inputs("kubernetes:core/v1:Secret").GetProperty("data").TryGetProperty(key, out _)
        );
        Assert.False(variable.TryGetProperty("value", out _));
    }

    [Fact]
    public async Task HealthyCallbacksRunAfterPositiveReplicaDeployment()
    {
        var calls = 0;
        await BuildCompute(compute =>
        {
            Assert.Throws<NotSupportedException>(() => compute.OnReady(_ => Task.CompletedTask));
            compute.OnHealthy(_ =>
            {
                Interlocked.Increment(ref calls);
                return Task.CompletedTask;
            });
        });
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(0, 2, false)]
    [InlineData(1, 1, false)]
    [InlineData(1, 2, true)]
    public async Task StaleGenerationOrMissingReadyPodSkipsAllHealthyCallbacks(
        int readyReplicas,
        int observedGeneration,
        bool terminating
    )
    {
        var mocks = new KubernetesMocks
        {
            LiveReady = readyReplicas,
            LiveGeneration = observedGeneration,
            Terminating = terminating,
        };
        var calls = 0;
        await BuildCompute(
            compute =>
            {
                Task Callback(ICompute _)
                {
                    calls++;
                    return Task.CompletedTask;
                }
                compute.OnHealthy(Callback);
                compute.Build();
                compute.OnHealthy(Callback);
            },
            mocks: mocks
        );
        Assert.Equal(0, calls);
        Assert.Single(
            mocks.Resources,
            resource => resource.Type == DeploymentType && resource.Id == "api-deployment-id"
        );
    }

    [Fact]
    public async Task RejectsZeroReplicasBeforeRegisteringWorkloadResources()
    {
        await BuildCompute(compute =>
        {
            compute.MinCount = compute.MaxCount = 0;
            Assert.Throws<ArgumentOutOfRangeException>(compute.Build);
            compute.MinCount = compute.MaxCount = 1;
        });
    }

    [Theory]
    [InlineData(8402)]
    [InlineData(9901)]
    [InlineData(80)]
    public async Task RejectsReservedListenersAndDuplicateTransports(int externalPort)
    {
        await BuildCompute(compute =>
        {
            compute.PortForwardings =
            [
                new()
                {
                    ContainerPort = 8402,
                    ExternalPort = 80,
                    Protocol = "HTTP",
                },
                new()
                {
                    ContainerPort = 9901,
                    ExternalPort = externalPort,
                    Protocol = "tcp",
                },
            ];
            Assert.Throws<ArgumentException>(compute.Build);
            compute.PortForwardings[1] = new()
            {
                ContainerPort = 9901,
                ExternalPort = 80,
                Protocol = "UDP",
            };
        });
    }

    [Fact]
    public async Task EcrRepositoryUrlAlreadyContainsTheRepositoryName()
    {
        var mocks = await BuildCompute(_ => { }, () => new EcrRegistry());
        Assert.Equal(
            "012345678901.dkr.ecr.us-east-1.amazonaws.com/api:v1",
            Container(mocks).GetProperty("image").GetString()
        );
    }

    [Fact]
    public async Task FlyRepositoryIsScopedToItsExistingApp()
    {
        var mocks = await BuildCompute(
            _ => { },
            () => new PulumiCrossCloud.Fly.FlyContainerRegistry("registry", "prod")
        );
        Assert.Equal("registry.fly.io/prod:v1", Container(mocks).GetProperty("image").GetString());
    }

    [Fact]
    public async Task RejectsOverlappingDirectAndOutputVariables()
    {
        await BuildCompute(compute =>
        {
            compute.AddEnvironmentVariable("ENV", Output.Create("old"));
            compute.EnvironmentVariables["ENV"] = "new";
            Assert.Throws<InvalidOperationException>(compute.Build);
            compute.AddEnvironmentVariable("ENV", "resolved");
        });
    }

    private static JsonElement Container(KubernetesMocks mocks) =>
        mocks
            .Inputs(DeploymentType)
            .GetProperty("spec")
            .GetProperty("template")
            .GetProperty("spec")
            .GetProperty("containers")[0];

    private sealed class EcrRegistry()
        : ComponentResource("test:index:Registry", "registry"),
            IContainerRegistry
    {
        public string Name => "api";
        public CloudProvider Provider => CloudProvider.AWS;
        public bool IsRepositoryScoped => true;
        public Output<string> Arn => Urn;
        public Resource Resource => this;
        public Output<string> RegistryUrlOutput =>
            Output.Create("012345678901.dkr.ecr.us-east-1.amazonaws.com/api");

        public IEnumerable<IPolicyStatement> GetPolicy(
            params ContainerRegistryPermissions[] permissions
        ) => [];

        public InputList<Pulumi.DockerBuild.Inputs.RegistryArgs> GetDockerBuildRegistryConfig() =>
            [];
    }

    private static async Task<KubernetesMocks> BuildCompute(
        Action<ICompute> configure,
        Func<IContainerRegistry>? createRegistry = null,
        KubernetesMocks? mocks = null
    )
    {
        mocks ??= new KubernetesMocks();
        await Deployment.TestAsync(
            mocks,
            new TestOptions { IsPreview = false },
            () =>
            {
                var provider = new Pulumi.Kubernetes.Provider("cluster");
                var factory = new BetterStackCloudResourceFactory(kubernetesProvider: provider);
                var registry =
                    createRegistry?.Invoke()
                    ?? new KoyebContainerRegistry("registry", "registry.example.com");
                var compute = factory.CreateCompute(
                    "api",
                    registry,
                    imageName: "api",
                    imageTag: "v1",
                    providerOptions: new BetterStackKubernetesOptions
                    {
                        Namespace = "workloads",
                        ImagePullSecretName = "pull-secret",
                    }
                );
                configure(compute);
                compute.Build();
            }
        );
        return mocks;
    }

    private sealed class KubernetesMocks : IMocks
    {
        public bool Terminating { get; init; }
        public int LiveReady { get; init; } = 1;
        public int LiveGeneration { get; init; } = 2;
        public ConcurrentBag<MockResourceArgs> Resources { get; } = [];

        public JsonElement Inputs(string type)
        {
            var resource = Assert.Single(Resources, r => r.Type == type);
            Assert.EndsWith("::cluster-id", resource.Provider);
            var inputs = JsonSerializer.SerializeToElement(resource.Inputs);
            Assert.Equal(
                "workloads",
                inputs.GetProperty("metadata").GetProperty("namespace").GetString()
            );
            return inputs;
        }

        public Task<(string? id, object state)> NewResourceAsync(MockResourceArgs args)
        {
            Resources.Add(args);
            var state = args.Inputs.ToDictionary();
            if (args.Type?.StartsWith("kubernetes:", StringComparison.Ordinal) == true)
                state["metadata"] = new Dictionary<string, object>
                {
                    ["name"] = args.Name + "-generated",
                    ["namespace"] = "workloads",
                };
            var isRead = !string.IsNullOrEmpty(args.Id);
            if (args.Type == DeploymentType && isRead)
            {
                state["metadata"] = new Dictionary<string, object>
                {
                    ["name"] = "api-deployment-generated",
                    ["generation"] = 2,
                };
                if (Terminating)
                    ((Dictionary<string, object>)state["metadata"])["deletionTimestamp"] =
                        "2026-12-02T00:00:00Z";
                state["spec"] = new Dictionary<string, object> { ["replicas"] = 1 };
                state["status"] = new Dictionary<string, object>
                {
                    ["observedGeneration"] = LiveGeneration,
                    ["replicas"] = 1,
                    ["readyReplicas"] = LiveReady,
                    ["availableReplicas"] = LiveReady,
                    ["updatedReplicas"] = 1,
                };
            }
            return Task.FromResult<(string?, object)>(
                (isRead ? args.Id : args.Name + "-id", state)
            );
        }

        public Task<object> CallAsync(MockCallArgs args) => throw new NotSupportedException();
    }
}
