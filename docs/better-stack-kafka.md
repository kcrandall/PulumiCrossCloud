# Kafka on Better Stack Cloud

The [C# sample](../samples/PulumiCrossCloud.Samples.BetterStackKafka/Program.cs) provisions a private, single-broker development cluster, an `events` topic and two Kafka users. The producer can write to that topic. The consumer can read it and join consumer groups. The sample uses the official BetterStack.Pulumi SDK directly. The core `IStreamEndpoint` models a replayable stream and returns IAM-style policy statements. Better Stack grants access through topic patterns on Kafka users. Its clients also need cluster-level bootstrap addresses and SASL credentials. [Provider schema](https://github.com/BetterStackHQ/pulumi-betterstack/blob/v1.5.9/provider/cmd/pulumi-resource-betterstack/schema.json)

## Run the sample

Install the .NET 10 SDK and Pulumi CLI, log in to a Pulumi backend, and supply your Better Stack Cloud token through `BETTERSTACK_API_TOKEN`. Choose a private network and cluster type available in your team's zone, and a cluster name unique to your organization. From the repository root, replace the example configuration values with yours.

```sh
cd samples/PulumiCrossCloud.Samples.BetterStackKafka
pulumi stack init dev
pulumi config set betterstack:availabilityZone us-west-2a
pulumi config set teamId YOUR_TEAM_ID
pulumi config set networkId YOUR_NETWORK_ID
pulumi config set clusterName YOUR_CLUSTER_NAME
pulumi config set clusterType KA1
pulumi preview
```

Run `pulumi up` to provision the billable cluster. A single broker has one copy of each partition. Set `pulumi config set brokerCount 3` before initial deployment if you need replication. Better Stack fixes the broker count at creation. [Kafka resource](https://github.com/BetterStackHQ/terraform-provider-betterstack/blob/v1.5.9/docs/resources/kafka.md)

## Connect a client

From a host that can reach every broker on the private network, configure the Kafka client using these stack outputs.

| Kafka client setting | Pulumi stack output |
| --- | --- |
| `bootstrap.servers` | `bootstrapServers` |
| `security.protocol` | `securityProtocol` |
| `sasl.mechanism` | `saslMechanism` |
| SASL username | `producerUsername` or `consumerUsername` |
| Topic name | `topic` |

Read individual values with commands such as `pulumi stack output bootstrapServers`. Retrieve the selected user's password using the `clusterId` and `producerUserId` or `consumerUserId` outputs with Better Stack's Kafka user credentials API and supply it to the client through your application's secret store. [Kafka user credentials API](https://betterstack.com/docs/cloud/api/kafka-users/credentials-kafka-user/)

## Remove the sample

The cluster and topic have deletion protection enabled. To intentionally delete them, apply the protection change before destroying the stack.

```sh
pulumi config set deletionProtection false
pulumi up
pulumi destroy
```
