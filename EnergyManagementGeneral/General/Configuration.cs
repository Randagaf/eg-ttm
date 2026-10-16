namespace EnergyManagementGeneral.General;

public class ClockConfiguration
{
    // Property Namen müssen EXAKT mit appsettings.json übereinstimmen!
    public DateTime StartTime { get; set; } = DateTime.Now;
    public double SpeedFactor { get; set; } = 1.0;
    public int TickIntervalMs { get; set; } = 1000;
    public int SimulatedMinutesPerTick { get; set; } = 15;
}

public class RabbitMqConfiguration
{
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 5672;
    public string Username { get; set; } = "guest";
    public string Password { get; set; } = "guest";
}