using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Pulumi;
using Pulumi.Kubernetes.Types.Inputs.Apps.V1;
using Pulumi.Kubernetes.Types.Inputs.Autoscaling.V2;
using Pulumi.Kubernetes.Types.Inputs.Core.V1;
using Pulumi.Kubernetes.Types.Inputs.Meta.V1;
using PulumiCrossCloud.Core;
using Deployment = Pulumi.Kubernetes.Apps.V1.Deployment;
using Kube = Pulumi.Kubernetes;
using Secret = Pulumi.Kubernetes.Core.V1.Secret;
using Service = Pulumi.Kubernetes.Core.V1.Service;

namespace PulumiCrossCloud.BetterStack;

internal sealed class BetterStackKubernetesCompute(
    string name,
    IContainerRegistry registry,
    string? imageName,
    string imageTag,
    IContainerImage? image,
    Kube.Provider provider,
    BetterStackKubernetesOptions options
) : ICompute
{
    private readonly Dictionary<string, Output<string>> _outputVariables = [];
    private readonly Dictionary<string, ISecret> _secrets = [];
    private readonly List<Func<ICompute, Task>> _callbacks = [];
    private readonly List<Resource> _dependencies = [];
    private Deployment? _deployment;
    private Service? _service;
    private Output<bool>? _liveHealth;

    public string Name => name;
    public IContainerRegistry ContainerRegistry => registry;
    public CloudProvider Provider => CloudProvider.BetterStack;
    public ComputeServiceType ServiceType => ComputeServiceType.BetterStackKubernetes;
    public Output<string> Arn =>
        _deployment?.Id ?? throw new InvalidOperationException("Call Build first.");
    public Output<string> ServiceUrl { get; private set; } = Output.Create("");
    public IEnumerable<ISecret> RequiredSecrets => _secrets.Values;
    public IDictionary<string, string> EnvironmentVariables { get; } =
        new Dictionary<string, string>();
    public int MinCount { get; set; } = 1;
    public int MaxCount { get; set; } = 1;
    public IHealthCheckConfiguration? HealthCheckConfiguration { get; set; }
    public IList<PortForwardingConfiguration> PortForwardings { get; set; } =
    [
        new()
        {
            ContainerPort = 8080,
            ExternalPort = 80,
            Protocol = "HTTP",
        },
    ];
    public string? MemoryLimit { get; set; }
    public string? CpuLimit { get; set; }

    public void AddRequiredSecret(ISecret secret, string? environmentVariableName = null)
    {
        if (string.IsNullOrWhiteSpace(environmentVariableName))
            throw new NotSupportedException(
                "Supply an environment variable for Kubernetes secret injection. Configure permission-only access with workload RBAC."
            );
        ValidateEnvironmentName(environmentVariableName);
        if (_secrets.Values.Any(existing => existing.Name == secret.Name))
            throw new ArgumentException(
                $"Secret '{secret.Name}' already has an environment mapping.",
                nameof(secret)
            );
        _secrets.Add(environmentVariableName, secret);
    }

    private static void ValidateEnvironmentName(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Any(c => c is < ' ' or > '~' or '='))
            throw new ArgumentException(
                "Environment names must contain printable ASCII characters other than '='.",
                nameof(name)
            );
    }

    public void AddEnvironmentVariable(string key, string value)
    {
        _outputVariables.Remove(key);
        EnvironmentVariables[key] = value;
    }

    public void AddEnvironmentVariable(string key, Output<string> value)
    {
        EnvironmentVariables.Remove(key);
        _outputVariables[key] = value;
    }

    public void AddEnvironmentVariables(IDictionary<string, string> variables)
    {
        foreach (var (key, value) in variables)
            AddEnvironmentVariable(key, value);
    }

    public ComputeConfigurationResponse GetConfiguration() =>
        new()
        {
            EnvironmentVariables = EnvironmentVariables.ToDictionary(),
            EnvironmentVariablesOutput = _outputVariables.ToDictionary(),
            RequiredSecrets = RequiredSecrets.ToArray(),
            SecretMappings = _secrets.ToDictionary(
                pair => pair.Value.Name,
                pair => (string?)pair.Key
            ),
        };

    public void AddPolicyStatement(IPolicyStatement statement) =>
        throw new NotSupportedException("Configure workload permissions using Kubernetes RBAC.");

    public IEnumerable<IPolicyStatement> GetPolicy(params ComputePermissions[] permissions) =>
        permissions.Length == 0
            ? []
            : throw new NotSupportedException(
                "Configure workload permissions using Kubernetes RBAC."
            );

    public IEnumerable<Resource> GetDependencies() => _dependencies;

    public void Build()
    {
        if (_deployment is not null)
            return;
        if (MinCount < 1 || MaxCount < MinCount)
            throw new ArgumentOutOfRangeException(
                nameof(MinCount),
                "Set MinCount to at least one and MaxCount to at least MinCount."
            );
        HashSet<(int Port, string Transport)> listeners = [];
        foreach (var port in PortForwardings)
        {
            if (port.ContainerPort is < 1 or > 65535 || port.ExternalPort is < 1 or > 65535)
                throw new ArgumentOutOfRangeException(nameof(PortForwardings));
            var external = port.ExternalPort ?? port.ContainerPort;
            if (external is 8402 or 9901)
                throw new ArgumentException(
                    $"Better Stack reserves public listener port {external}.",
                    nameof(PortForwardings)
                );
            var transport = Transport(port.Protocol);
            if (!listeners.Add((external, transport)))
                throw new ArgumentException(
                    $"Duplicate public listener on {transport} port {external}.",
                    nameof(PortForwardings)
                );
        }
        if (
            _secrets.Keys.Any(key =>
                EnvironmentVariables.ContainsKey(key) || _outputVariables.ContainsKey(key)
            )
        )
            throw new InvalidOperationException(
                "Secret mappings and environment variables must use distinct names."
            );

        if (_outputVariables.Keys.Any(EnvironmentVariables.ContainsKey))
            throw new InvalidOperationException(
                "A plain and output environment variable have the same name."
            );

        foreach (var key in EnvironmentVariables.Keys.Concat(_outputVariables.Keys))
            ValidateEnvironmentName(key);

        var container = CreateContainer();
        var pod = new PodSpecArgs { Containers = [container] };
        if (options.ImagePullSecretName is not null)
            pod.ImagePullSecrets.Add(
                new LocalObjectReferenceArgs { Name = options.ImagePullSecretName }
            );

        // The selector must stay stable across updates and must not select another stack's pods.
        var identity =
            $"{Pulumi.Deployment.Instance.ProjectName}/{Pulumi.Deployment.Instance.StackName}/{Name}";
        var label = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[
            ..32
        ];
        var labels = new InputMap<string> { { "app.kubernetes.io/instance", label } };
        var autoscale = MaxCount > MinCount;
        var workloadOptions = new CustomResourceOptions
        {
            Provider = provider,
            DependsOn = [registry.Resource],
        };
        if (autoscale)
            workloadOptions.IgnoreChanges.Add("spec.replicas");
        if (image?.Resource is { } imageResource)
            workloadOptions.DependsOn.Add(imageResource);
        _deployment = new Deployment(
            $"{Name}-deployment",
            new DeploymentArgs
            {
                Metadata = Metadata(),
                Spec = new DeploymentSpecArgs
                {
                    Replicas = MinCount,
                    Selector = new LabelSelectorArgs { MatchLabels = labels },
                    Template = new PodTemplateSpecArgs
                    {
                        Metadata = new ObjectMetaArgs { Labels = labels },
                        Spec = pod,
                    },
                },
            },
            workloadOptions
        );
        _dependencies.Add(_deployment);
        if (autoscale)
            CreateAutoscaler();
        if (PortForwardings.Count > 0)
            CreateService(labels);
        foreach (var action in _callbacks)
            Schedule(action);
    }

    private ContainerArgs CreateContainer()
    {
        var container = new ContainerArgs { Name = "app", Image = ResolveImage() };
        var quantities = new InputMap<string>();
        if (CpuLimit is not null || MaxCount > MinCount)
            quantities.Add("cpu", CpuLimit ?? "250m");
        if (MemoryLimit is not null)
            quantities.Add("memory", MemoryLimit);
        container.Resources = new ResourceRequirementsArgs
        {
            Limits = quantities,
            Requests = quantities,
        };
        foreach (
            var port in PortForwardings.DistinctBy(port =>
                (port.ContainerPort, Transport(port.Protocol))
            )
        )
            container.Ports.Add(
                new ContainerPortArgs
                {
                    ContainerPortValue = port.ContainerPort,
                    Protocol = Transport(port.Protocol),
                }
            );
        foreach (var (key, value) in EnvironmentVariables)
            container.Env.Add(new EnvVarArgs { Name = key, Value = value });
        foreach (var (key, value) in _outputVariables)
            container.Env.Add(new EnvVarArgs { Name = key, Value = value });
        if (HealthCheckConfiguration is { } health)
        {
            var port = PortForwardings.FirstOrDefault(port =>
                port.Protocol?.ToUpperInvariant() is "HTTP" or "HTTPS"
            );
            if (port.ContainerPort == 0)
                port = PortForwardings.FirstOrDefault(port => Transport(port.Protocol) == "TCP");
            if (port.ContainerPort == 0)
                throw new InvalidOperationException(
                    "HTTP health checks require an HTTP, HTTPS, or TCP application port."
                );
            container.ReadinessProbe = CreateProbe(health, port, false);
            if (
                health.StartupTimeoutSeconds.HasValue
                || health.StartupIntervalSeconds.HasValue
                || health.StartupUnhealthyThreshold.HasValue
            )
                container.StartupProbe = CreateProbe(health, port, true);
        }
        if (_secrets.Count > 0)
            AddSecretReferences(container);
        return container;
    }

    private static string SecretKey(string variable) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(variable)));

    private void AddSecretReferences(ContainerArgs container)
    {
        var data = new InputMap<string>();
        foreach (var (key, secret) in _secrets)
        {
            data.Add(
                SecretKey(key),
                Output.CreateSecret(
                    secret.Value.Apply(value =>
                        Convert.ToBase64String(
                            Encoding.UTF8.GetBytes(
                                value
                                    ?? throw new InvalidOperationException(
                                        $"Secret '{secret.Name}' has no value."
                                    )
                            )
                        )
                    )
                )
            );
        }
        // A generated replacement name rolls the deployment on rotation of env-backed secrets.
        var kubernetesSecret = new Secret(
            $"{Name}-env",
            new SecretArgs
            {
                Metadata = Metadata(),
                Type = "Opaque",
                Immutable = true,
                Data = data,
            },
            new CustomResourceOptions
            {
                Provider = provider,
                ReplaceOnChanges = ["data"],
                DependsOn = _secrets
                    .Values.Select(secret => secret.ValueResource)
                    .Distinct()
                    .ToList(),
            }
        );
        _dependencies.Add(kubernetesSecret);
        foreach (var key in _secrets.Keys)
            container.Env.Add(
                new EnvVarArgs
                {
                    Name = key,
                    ValueFrom = new EnvVarSourceArgs
                    {
                        SecretKeyRef = new SecretKeySelectorArgs
                        {
                            Name = kubernetesSecret.Metadata.Apply(metadata => metadata.Name),
                            Key = SecretKey(key),
                        },
                    },
                }
            );
    }

    private Output<string> ResolveImage()
    {
        if (image is not null)
            return (
                image.DeploymentResult
                ?? throw new InvalidOperationException($"Push image '{image.Name}' before Build.")
            ).Apply(result =>
                !string.IsNullOrWhiteSpace(result.ImageUrl)
                    ? result.ImageUrl
                    : throw new InvalidOperationException("Pushed image has no URL.")
            );
        return registry.GetImageRepository(imageName).Apply(repository => $"{repository}:{imageTag}");
    }

    private static ProbeArgs CreateProbe(
        IHealthCheckConfiguration health,
        PortForwardingConfiguration port,
        bool startup
    ) =>
        new()
        {
            HttpGet = new HTTPGetActionArgs
            {
                Path = health.Path,
                Port = port.ContainerPort,
                Scheme =
                    port.Protocol?.Equals("HTTPS", StringComparison.OrdinalIgnoreCase) == true
                        ? "HTTPS"
                        : "HTTP",
            },
            PeriodSeconds = startup
                ? health.StartupIntervalSeconds ?? health.IntervalSeconds
                : health.IntervalSeconds,
            TimeoutSeconds = startup
                ? health.StartupTimeoutSeconds ?? health.TimeoutSeconds
                : health.TimeoutSeconds,
            FailureThreshold = startup
                ? health.StartupUnhealthyThreshold ?? health.UnhealthyThreshold
                : health.UnhealthyThreshold,
            SuccessThreshold = startup ? 1 : health.HealthyThreshold,
        };

    private ObjectMetaArgs Metadata() => new() { Namespace = options.Namespace };

    private void CreateAutoscaler()
    {
        _dependencies.Add(
            new Kube.Autoscaling.V2.HorizontalPodAutoscaler(
                $"{Name}-autoscaler",
                new HorizontalPodAutoscalerArgs
                {
                    Metadata = Metadata(),
                    Spec = new HorizontalPodAutoscalerSpecArgs
                    {
                        MinReplicas = MinCount,
                        MaxReplicas = MaxCount,
                        ScaleTargetRef = new CrossVersionObjectReferenceArgs
                        {
                            ApiVersion = "apps/v1",
                            Kind = "Deployment",
                            Name = _deployment!.Metadata.Apply(metadata => metadata.Name),
                        },
                        Metrics =
                        [
                            new MetricSpecArgs
                            {
                                Type = "Resource",
                                Resource = new ResourceMetricSourceArgs
                                {
                                    Name = "cpu",
                                    Target = new MetricTargetArgs
                                    {
                                        Type = "Utilization",
                                        AverageUtilization = 60,
                                    },
                                },
                            },
                        ],
                    },
                },
                new CustomResourceOptions { Provider = provider }
            )
        );
    }

    private static string Transport(string? protocol) =>
        protocol?.ToUpperInvariant() switch
        {
            null or "TCP" or "HTTP" or "HTTPS" => "TCP",
            "UDP" => "UDP",
            _ => throw new ArgumentException($"Unsupported service protocol '{protocol}'."),
        };

    private void CreateService(InputMap<string> labels)
    {
        var ports = PortForwardings
            .Select(
                (port, index) =>
                    new ServicePortArgs
                    {
                        Name = $"port-{index}",
                        TargetPort = port.ContainerPort,
                        Port = port.ExternalPort ?? port.ContainerPort,
                        Protocol = Transport(port.Protocol),
                    }
            )
            .ToList();
        _service = new Service(
            $"{Name}-service",
            new ServiceArgs
            {
                Metadata = Metadata(),
                Spec = new ServiceSpecArgs
                {
                    Type = "LoadBalancer",
                    Selector = labels,
                    Ports = ports,
                },
            },
            new CustomResourceOptions { Provider = provider, DependsOn = [_deployment!] }
        );
        _dependencies.Add(_service);
        var primary = PortForwardings[0];
        var scheme = primary.Protocol?.ToLowerInvariant() ?? "tcp";
        var externalPort = primary.ExternalPort ?? primary.ContainerPort;
        ServiceUrl = _service.Status.Apply(status =>
        {
            var ingress = status?.LoadBalancer?.Ingress.FirstOrDefault();
            var host = ingress?.Ip ?? ingress?.Hostname;
            return string.IsNullOrEmpty(host)
                ? ""
                : new UriBuilder(scheme, host, externalPort).Uri.GetLeftPart(UriPartial.Authority);
        });
    }

    public IEnumerable<DnsRecord> GetRequiredDnsRecords(IEnumerable<string> names)
    {
        if (_service is null)
            throw new InvalidOperationException(
                "Build a workload with a public port before requesting DNS records."
            );
        var ipv4 = _service.Status.Apply(status =>
            status
                ?.LoadBalancer?.Ingress.Select(entry => entry.Ip)
                .FirstOrDefault(ip =>
                    IPAddress.TryParse(ip, out var address)
                    && address.AddressFamily == AddressFamily.InterNetwork
                )
            ?? throw new InvalidOperationException(
                "The Better Stack load balancer has no public IPv4 address."
            )
        );
        return names.Select(host => new DnsRecord(DnsRecordType.A, host, ipv4, $"{host}-a"));
    }

    public void OnReady(params Func<ICompute, Task>[] actions) =>
        throw new NotSupportedException(
            "The Kubernetes provider waits for rollout readiness. Use OnHealthy for a callback after rollout."
        );

    public void OnHealthy(params Func<ICompute, Task>[] actions)
    {
        if (_deployment is null)
            _callbacks.AddRange(actions);
        else
            foreach (var action in actions)
                Schedule(action);
    }

    private void Schedule(Func<ICompute, Task> action)
    {
        _liveHealth ??= ReadLiveHealth();
        if (!Pulumi.Deployment.Instance.IsDryRun)
            _liveHealth.Apply(async healthy =>
            {
                if (healthy)
                    await action(this);
            });
    }

    private Output<bool> ReadLiveHealth()
    {
        // Managed outputs can be cached on an unchanged update. A separate read observes the
        // actual controller generation and pod counts before running application callbacks.
        var live = Deployment.Get(
            $"{Name}-health",
            _deployment!.Id,
            new CustomResourceOptions { Provider = provider, DependsOn = _dependencies }
        );
        return Output
            .Tuple(live.Metadata, live.Spec, live.Status)
            .Apply(result =>
            {
                var (metadata, spec, status) = result;
                var desired = spec?.Replicas;
                return desired is > 0
                    && metadata?.Generation is > 0
                    && metadata.DeletionTimestamp is null
                    && status?.ObservedGeneration == metadata.Generation
                    && status.UpdatedReplicas == desired
                    && status.ReadyReplicas == desired
                    && status.AvailableReplicas == desired
                    && status.Replicas == desired;
            });
    }
}
