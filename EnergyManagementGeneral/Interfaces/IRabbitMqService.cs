namespace EnergyManagementGeneral.Interfaces;

public interface IRabbitMqService
{
    Task PublishAsync<T>(string exchange, string routingKey, T message);
    Task<IDisposable> SubscribeAsync<T>(string queueName, string exchangeName, Func<T, Task> handler, string routingKey = "");
    Task DeclareTopologyAsync();
}