# Local Kafka example

The Compose stack starts a single-node Kafka broker and creates these topics:
`pipeline-in`, `pipeline-out`, `pipeline-start`, and `pipeline-stop`.
Automatic topic creation is disabled.

Use `kafka:19092` as the bootstrap server from the Compose backend, or
`localhost:9092` from the host. The local broker uses plaintext and has no
authentication; do not use this configuration in production.

Kafka brokers can advertise additional broker addresses. PipelineBuilder's
bootstrap-host allowlist cannot restrict those addresses. The Compose stack
explicitly enables unrestricted discovery for this local example. In other
environments, enable `PipelineKafka__AllowUnrestrictedBrokerDiscovery=true`
only with trusted brokers and network-level outbound restrictions.

Publish a JSON object to the input topic:

```sh
docker compose exec -T kafka /opt/kafka/bin/kafka-console-producer.sh --bootstrap-server kafka:19092 --topic pipeline-in
```

Enter one JSON object per line, matching the schema configured in the pipeline.
Use Ctrl+D to finish.

Read the output topic:

```sh
docker compose exec kafka /opt/kafka/bin/kafka-console-consumer.sh --bootstrap-server kafka:19092 --topic pipeline-out --from-beginning
```

The local broker stores its data inside the container. Removing the container
also removes its topics, messages, and committed offsets; the topic initializer
recreates the example topics on the next startup.
