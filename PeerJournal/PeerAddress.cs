using System.Net;
using System.Net.Sockets;

namespace Neos.PeerJournal;

// Numeric, exact interface bindings only. A private IP is a routing constraint,
// not device authentication; the transport separately requires the enrolled leaf pin.
internal static class PeerAddress {
    internal static IPAddress Parse(string value) {
        if (!IPAddress.TryParse(value,out var address) || !string.Equals(address.ToString(),value,StringComparison.Ordinal) ||
            address.AddressFamily!=AddressFamily.InterNetwork || !IsSupported(address))
            throw new ArgumentException("Nur eine konkrete, kanonische private IPv4-Adresse oder eine lokale Testadresse ist zulässig.");
        return address;
    }

    private static bool IsSupported(IPAddress address) {
        var b=address.GetAddressBytes();
        // Reject all-zeros/all-ones host octets conservatively, without assuming
        // a subnet mask or granting trust based on any subnet.
        if (b[3] is 0 or 255) return false;
        return b[0] is 10 or 127 || b[0]==172 && b[1] is >=16 and <=31 || b[0]==192 && b[1]==168;
    }
}
