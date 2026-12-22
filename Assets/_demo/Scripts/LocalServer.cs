using System;
using System.Net;
using System.Net.Sockets;
using SaiGame.Services;
using UnityEngine;

namespace SaiGame.MatchmakingDemo
{
    /// <summary>
    /// Keeps the demo on a local Sai Server. The SDK falls back to production when no endpoint
    /// override is set, so every scene calls Enforce before it talks to the server.
    /// </summary>
    public static class LocalServer
    {
        public const string DefaultUrl = "http://localhost:82";

        private static string url = DefaultUrl;
        private static string checkedUrl;
        private static bool checkedResult;

        public static string Url => url;

        public static void Configure(string baseUrl)
        {
            url = string.IsNullOrWhiteSpace(baseUrl) ? DefaultUrl : baseUrl.Trim().TrimEnd('/');
        }

        /// <summary>Points SaiServer at the local URL. False means the URL is not local and nothing may be sent.</summary>
        public static bool Enforce(out string error)
        {
            error = null;
            if (SaiServer.Instance == null) error = "SaiServer is missing from the scene.";
            else if (!IsLocal(url)) error = $"Blocked: {url} is not a local address. This demo never calls production.";
            if (error != null) return false;
            if (SaiServer.Instance.BaseUrl != url) SaiServer.Instance.SetServerEndpointOverride(url);
            return true;
        }

        /// <summary>True only when every address of the host is loopback or in a private network.</summary>
        public static bool IsLocal(string baseUrl)
        {
            if (baseUrl == checkedUrl) return checkedResult;
            checkedUrl = baseUrl;
            checkedResult = Resolve(baseUrl);
            return checkedResult;
        }

        private static bool Resolve(string baseUrl)
        {
            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out Uri uri)) return false;
            if (uri.IsLoopback) return true;
            try
            {
                IPAddress[] addresses = Dns.GetHostAddresses(uri.DnsSafeHost);
                foreach (IPAddress address in addresses)
                    if (!IsPrivate(address)) return false;
                return addresses.Length > 0;
            }
            catch (SocketException)
            {
                return false;
            }
        }

        private static bool IsPrivate(IPAddress address)
        {
            if (IPAddress.IsLoopback(address)) return true;
            if (address.AddressFamily != AddressFamily.InterNetwork) return address.IsIPv6LinkLocal || address.IsIPv6SiteLocal;
            byte[] b = address.GetAddressBytes();
            return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] < 32) || (b[0] == 192 && b[1] == 168);
        }
    }
}
