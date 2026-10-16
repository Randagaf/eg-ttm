namespace EnergyManagementGeneral.General;

public class TimeInterval
{
    public DateTime Start { get; set; }
    private DateTime End => Start.AddMinutes(15);
    public double EnergyKwh { get; set; }
    public int phase { get; set; }

    /// <summary>
    /// for debugging...
    /// </summary>
    /// <returns></returns>
    public override string ToString()
    {
        return $"{phase}: EnergyCons: {EnergyKwh:N2}, Start: {Start:dd-MM HH:mm} End: {End:dd-MM HH:mm}";
    }

    /// <summary>
    /// For simulation
    /// </summary>
    /// <returns></returns>
    //public string ToConsoleOutput(EnergyMeter meter)
    //{
    //    int barWidth = 10;
    //    var percentage = (int)(EnergyKwh / meter.MaxEnergyPerSample * 100);
    //    var filled = (int)(EnergyKwh / meter.MaxEnergyPerSample * barWidth);
    //    
    //    //to avoid negative values
    //    if (filled > barWidth)
    //        filled = barWidth;
    //    
    //    var bar = new string('■', filled) + new string('□', barWidth - filled);
    //    return $"{$"{meter.Name}:",-20}{EnergyKwh,10:N0} kWh [{bar}] {percentage:N0}%";
    //}
}