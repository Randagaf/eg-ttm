using System.Text;
using System.Text.Json;
using EnergyManagementGeneral.Interfaces;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace EnergyManagementGeneral.General;

public class RabbitMqService : IRabbitMqService
{
    private readonly IConnection _connection;
    private readonly IChannel _channel;

    public RabbitMqService(IConnection connection, IChannel channel)
    {
        _connection = connection;
        _channel = channel;
    }
    
    /// <summary>
    /// Sends message to an exchange
    /// </summary>
    /// <param name="exchange">the exchange</param>
    /// <param name="routingKey">the routing key</param>
    /// <param name="message">message to be sent</param>
    /// <typeparam name="T"></typeparam>
    public async Task PublishAsync<T>(string exchange, string routingKey, T message)
    {
        var json = JsonSerializer.Serialize(message); //serialize the message as JSON file
        var body = Encoding.UTF8.GetBytes(json); //the message body

        //adjust message-properties
        var properties = new BasicProperties()
        {
            Persistent = true,  //keep message even if RabbitMqService is restarting
            ContentType = "application/json",
            Timestamp = new AmqpTimestamp(DateTimeOffset.UtcNow.ToUnixTimeSeconds())
        };
            
        //sends message
        await _channel.BasicPublishAsync(
            exchange: exchange,
            routingKey: routingKey,
            mandatory: false,
            basicProperties: properties,
            body: body
        );
        
        //dummy task => actually not doing anything
        await Task.CompletedTask;
    }

    public async Task<IDisposable> SubscribeAsync<T>(string queueName, string exchangeName, Func<T, Task> handler, string routingKey = "")
    {
        var consumer = new AsyncEventingBasicConsumer(_channel);

        //declare listener queue
        await _channel.QueueDeclareAsync(
            queue: queueName, //should be unique -> otherwise we will skip some ticks; with unique every listener receives every message from ClockService
            durable: true,
            exclusive: false,
            autoDelete: true, //deleted after listener is stopped
            arguments: null);
        
        //bind to queue
        await _channel.QueueBindAsync(
            queue: queueName,
            exchange: exchangeName,
            routingKey: routingKey); // bei fanout leer

        //consume message from queue
        consumer.ReceivedAsync += async (sender, ea) =>
        {
            var json = Encoding.UTF8.GetString(ea.Body.ToArray());
            var message = JsonSerializer.Deserialize<T>(json);

            if (message != null) 
                await handler(message);

            await _channel.BasicAckAsync(ea.DeliveryTag, false);
        };

        //acknowledge tick from queue
        await _channel.BasicConsumeAsync(
            queue: queueName,
            autoAck: false,
            consumer: consumer
        );
        
        // Rückgabe eines Dummy-Disposables, da RabbitMQ kein echtes IDisposable für Consumer bietet
        return new DisposableAction(() =>
        {
            _channel.BasicCancelAsync(consumer.ToString());
        });
    }

    public async Task DeclareTopologyAsync()
    {
        //declare exchanges
        await _channel.ExchangeDeclareAsync("energy.time.tick", ExchangeType.Fanout, durable: true, autoDelete: false);
        await _channel.ExchangeDeclareAsync("energy.readings", ExchangeType.Topic, durable: true);
        await _channel.ExchangeDeclareAsync("energy.registry", ExchangeType.Fanout, durable: true);
        await _channel.ExchangeDeclareAsync("energy.balance", ExchangeType.Fanout, durable: true);

        await _channel.QueueDeclareAsync(
            queue: "energy.time.control",
            durable: true,         // probably same as before
            exclusive: false,
            autoDelete: false,     // match the existing setting
            arguments: null);
    }
}

public class DisposableAction : IDisposable
{
    private readonly Action _dispose;

    public DisposableAction(Action dispose)
    {
        _dispose = dispose;
    }

    public void Dispose()
    {
        _dispose();
    }
}

public class RabbitMqServiceFactory
{
    public async Task<IRabbitMqService> CreateAsync(RabbitMqConfiguration? rabbitMqConfiguration)
    {
        var factory = new ConnectionFactory
        {
            HostName = rabbitMqConfiguration.Host,
            Port = rabbitMqConfiguration.Port,
            UserName = rabbitMqConfiguration.Username,
            Password = rabbitMqConfiguration.Password,
        };

        var connection = await factory.CreateConnectionAsync();
        var channel = await connection.CreateChannelAsync();

        return new RabbitMqService(connection, channel);
    }
}

