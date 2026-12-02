using Pulumi;
using Pulumi.BetterStack;
using Pulumi.BetterStack.Inputs;

return await Deployment.RunAsync(() =>
{
    var config = new Pulumi.Config();
    var protect = config.GetBoolean("deletionProtection") ?? true;
    var cluster = new Kafka(
        "cluster",
        new KafkaArgs
        {
            Name = config.Require("clusterName"),
            TeamId = config.Require("teamId"),
            Type = config.Require("clusterType"),
            BrokerCount = config.GetInt32("brokerCount") ?? 1,
            NetworkIds = { config.Require("networkId") },
            PublicAccess = false,
            DeletionProtection = protect,
        }
    );
    var topic = new KafkaTopic(
        "events",
        new KafkaTopicArgs
        {
            KafkaId = cluster.Id,
            Name = "events",
            Partitions = 1,
            DeletionProtection = protect,
        }
    );

    KafkaUser CreateUser(string username, string permission) =>
        new(
            username,
            new KafkaUserArgs
            {
                KafkaId = cluster.Id,
                Username = username,
                Privileges =
                {
                    new KafkaUserPrivilegeArgs
                    {
                        TopicPattern = topic.Name,
                        Permission = permission,
                    },
                },
            }
        );

    var producer = CreateUser("producer", "produce");
    var consumer = CreateUser("consumer", "consume");
    return new Dictionary<string, object?>
    {
        ["clusterId"] = cluster.Id,
        ["producerUserId"] = producer.Id,
        ["consumerUserId"] = consumer.Id,
        ["bootstrapServers"] = cluster.Endpoint.Apply(e => e.BootstrapServers),
        ["securityProtocol"] = cluster.Endpoint.Apply(e => e.SecurityProtocol),
        ["saslMechanism"] = cluster.Endpoint.Apply(e => e.SaslMechanism),
        ["topic"] = topic.Name,
        ["producerUsername"] = producer.Username,
        ["consumerUsername"] = consumer.Username,
    };
});
