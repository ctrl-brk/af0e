using RigCommander.Abstractions;
using RigCommander.Radios.Icom;
using RigCommander.Radios.Yaesu;

namespace RigCommander;

public static class RadioFactory
{
    public static IRadio Create(RadioProfileSettings profile, ILoggerFactory? loggerFactory = null)
    {
        return profile.Kind switch
        {
            RadioProfileKind.Icom => CreateIcom(profile, loggerFactory),
            RadioProfileKind.Yaesu => CreateYaesu(profile, loggerFactory),
            _ => throw new InvalidOperationException($"Unsupported radio kind '{profile.Kind}'.")
        };
    }

#pragma warning disable CA1859
    private static IRadio CreateIcom(RadioProfileSettings profile, ILoggerFactory? loggerFactory)
    {
        if (profile.Icom is null)
            throw new InvalidOperationException($"Profile '{profile.Name}' is missing its Icom block.");

        var icom = profile.Icom;
        return profile.Name switch
        {
            "IC-7410" => new IC_7410(portName: icom.PortName, baudRate: icom.BaudRate, radioAddress: icom.RadioAddress, controllerAddress: icom.ControllerAddress,
                logger: loggerFactory?.CreateLogger<CivIcomSerial>()),
            "IC-9100" => new IC_9100(portName: icom.PortName, baudRate: icom.BaudRate, radioAddress: icom.RadioAddress, controllerAddress: icom.ControllerAddress,
                logger: loggerFactory?.CreateLogger<CivIcomSerial>()),
            _ => throw new InvalidOperationException($"Unsupported radio name '{profile.Name}'.")
        };
    }

    private static IRadio CreateYaesu(RadioProfileSettings profile, ILoggerFactory? loggerFactory)
    {
        if (profile.Yaesu is null)
            throw new InvalidOperationException($"Profile '{profile.Name}' is missing its Yaesu block.");

        var yaesu = profile.Yaesu;
        if (string.Equals(profile.Name, "FTX-1", StringComparison.OrdinalIgnoreCase))
            return new FTX_1(
                portName: yaesu.PortName,
                baudRate: yaesu.BaudRate,
                dtrEnable: yaesu.DtrEnable,
                rtsEnable: yaesu.RtsEnable,
                replyDelayMs: yaesu.ReplyDelayMs,
                readTimeoutMs: yaesu.ReadTimeoutMs,
                stopBits: yaesu.StopBits,
                logger: loggerFactory?.CreateLogger<FTX_1>());

        return new FT_897(
            portName: yaesu.PortName,
            baudRate: yaesu.BaudRate,
            dtrEnable: yaesu.DtrEnable,
            rtsEnable: yaesu.RtsEnable,
            replyDelayMs: yaesu.ReplyDelayMs,
            readTimeoutMs: yaesu.ReadTimeoutMs,
            logger: loggerFactory?.CreateLogger<FT_897>());
    }
}
