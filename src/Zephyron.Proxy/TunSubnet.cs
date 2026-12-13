using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Zephyron.Proxy;

/// <summary>
/// Подсеть адаптера TUN, не занятая другими адаптерами.
/// </summary>
/// <remarks>
/// Отчёт 13.12: после перезагрузки sing-box не поднимался — «configure tun interface: set ipv4
/// address: The object already exists». У человека Hyper-V: его «vEthernet (Default Switch)»
/// при каждой загрузке берёт случайную подсеть из 172.16.0.0/12 и на этот раз взял ту, где
/// наш 172.19.0.1. Поэтому адрес TUN выбирается из нескольких, первым свободным.
/// </remarks>
public static class TunSubnet
{
    /// <summary>Кандидаты по порядку: прежний — первым, чтобы у всех, у кого он свободен, ничего не менялось.</summary>
    public static readonly IReadOnlyList<string> Candidates =
        ["172.19.0.1/30", "10.255.255.253/30", "192.168.255.253/30", "172.31.255.253/30"];

    /// <summary>Свободная подсеть для TUN по нынешним адаптерам системы.</summary>
    public static string Pick() => Pick(Taken());

    /// <summary>Первая из <see cref="Candidates"/>, что не пересекается ни с одной занятой; все заняты — первая.</summary>
    public static string Pick(IEnumerable<(IPAddress Address, int Prefix)> taken)
    {
        var networks = taken.Where(t => t.Address.AddressFamily == AddressFamily.InterNetwork).ToList();

        foreach (var candidate in Candidates)
        {
            var parts = candidate.Split('/');
            var (address, prefix) = (IPAddress.Parse(parts[0]), int.Parse(parts[1]));

            if (!networks.Any(n => Overlap(n.Address, n.Prefix, address, prefix)))
                return candidate;
        }

        return Candidates[0];
    }

    /// <summary>Пересекаются ли две сети: совпадают по общей, более короткой маске.</summary>
    internal static bool Overlap(IPAddress a, int prefixA, IPAddress b, int prefixB)
    {
        int prefix = Math.Clamp(Math.Min(prefixA, prefixB), 0, 32);
        uint mask = prefix == 0 ? 0 : uint.MaxValue << (32 - prefix);
        return (Value(a) & mask) == (Value(b) & mask);
    }

    private static uint Value(IPAddress address)
    {
        var b = address.GetAddressBytes();
        return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
    }

    /// <summary>Адреса чужих адаптеров; наш TUN (sing-tun) не в счёт — иначе на перезапуске адрес скакал бы.</summary>
    private static IEnumerable<(IPAddress Address, int Prefix)> Taken()
    {
        NetworkInterface[] all;

        try
        {
            all = NetworkInterface.GetAllNetworkInterfaces();
        }
        catch (NetworkInformationException)
        {
            yield break;
        }

        foreach (var adapter in all)
        {
            if (adapter.Description.Contains("sing-tun", StringComparison.OrdinalIgnoreCase))
                continue;

            UnicastIPAddressInformationCollection addresses;

            try
            {
                addresses = adapter.GetIPProperties().UnicastAddresses;
            }
            catch (NetworkInformationException)
            {
                continue;
            }

            foreach (var unicast in addresses)
                yield return (unicast.Address, unicast.PrefixLength);
        }
    }
}
