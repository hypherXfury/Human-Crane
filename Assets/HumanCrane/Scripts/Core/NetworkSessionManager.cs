using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using Unity.Services.Authentication;
using Unity.Services.Core;
using Unity.Services.Relay;
using Unity.Services.Relay.Models;
using UnityEngine;
using UnityEngine.Serialization;

namespace HumanCrane
{
    /// <summary>
    /// Starts/stops host and client sessions, caps the session at 4 players (GDD: 2–4 online co-op)
    /// and places joining players on the current challenge's spawn points.
    ///
    /// Online play uses Unity Relay: the host gets a short room code and friends type it to join. No IP addresses,
    /// port forwarding or firewall changes, and it works between different networks/cities. All traffic goes through
    /// Unity's relay servers; the region with the best ping is picked automatically.
    /// A same-PC test mode (127.0.0.1) needs no internet, for Multiplayer Play Mode or several builds on one PC.
    ///
    /// Put this on the same GameObject as the NetworkManager and UnityTransport components.
    /// </summary>
    [RequireComponent(typeof(NetworkManager))]
    public class NetworkSessionManager : MonoBehaviour
    {
        public enum SessionKind { None, Online, LocalTest }

        public const int MaxCodeLength = 10; // Relay codes are 6 characters; allow a little slack while typing
        const string RelayConnectionType = "dtls"; // encrypted UDP to the relay server
        const string LocalAddress = "127.0.0.1";

        public static NetworkSessionManager Instance { get; private set; }

        [SerializeField, Range(1, 4)] int maxPlayers = 4;
        [SerializeField, FormerlySerializedAs("defaultPort"), Tooltip("Only used by the same-PC test mode.")]
        ushort localTestPort = 7777;

        public int MaxPlayers => maxPlayers;
        public SessionKind Kind { get; private set; }
        /// <summary>Room code of the current online session (host and clients); empty otherwise.</summary>
        public string JoinCode { get; private set; } = "";
        /// <summary>True while signing in / creating / looking up a room, before Netcode starts.</summary>
        public bool IsBusy { get; private set; }
        public string BusyText { get; private set; } = "";
        public string LastDisconnectReason { get; private set; } = "";

        // One throwaway anonymous Unity player per running game. A separate profile per process lets several
        // instances on one PC (Multiplayer Play Mode, two builds) sign in at the same time.
        static readonly string AuthProfile = "hc" + Guid.NewGuid().ToString("N").Substring(0, 16);
        static Task servicesTask;
        static Task signInTask;

        NetworkManager networkManager;
        int attempt; // bumped by Cancel so a late async result is ignored
        bool connectedOnce;
        // Host: names from approved connection requests, picked up when each player object spawns.
        readonly Dictionary<ulong, string> requestedNames = new Dictionary<ulong, string>();

        void Awake()
        {
            Instance = this;
            networkManager = GetComponent<NetworkManager>();

            // Keep simulating and sending while another window has focus (essential when testing several
            // players on one machine).
            Application.runInBackground = true;
        }

        void OnEnable()
        {
            if (networkManager == null) networkManager = GetComponent<NetworkManager>();
            networkManager.ConnectionApprovalCallback = ApprovalCheck;
            networkManager.OnClientConnectedCallback += OnClientConnected;
            networkManager.OnClientDisconnectCallback += OnClientDisconnect;
            networkManager.OnTransportFailure += OnTransportFailure;
        }

        void OnDisable()
        {
            if (networkManager == null) return;
            if (networkManager.ConnectionApprovalCallback == ApprovalCheck) networkManager.ConnectionApprovalCallback = null;
            networkManager.OnClientConnectedCallback -= OnClientConnected;
            networkManager.OnClientDisconnectCallback -= OnClientDisconnect;
            networkManager.OnTransportFailure -= OnTransportFailure;
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        void OnApplicationQuit()
        {
            // The anonymous player is per run (see AuthProfile), so don't leave its credentials in PlayerPrefs.
            try
            {
                if (UnityServices.State == ServicesInitializationState.Initialized && AuthenticationService.Instance.IsSignedIn)
                {
                    AuthenticationService.Instance.SignOut(true);
                }
            }
            catch (Exception)
            {
                // Quitting anyway.
            }
        }

        public bool IsSessionActive => networkManager != null && (networkManager.IsServer || networkManager.IsClient);

        // ---------------------------------------------------------------- online (Relay room codes)

        /// <summary>Creates a Relay room, then starts hosting. <see cref="JoinCode"/> holds the code to share.</summary>
        public async void HostOnline()
        {
            if (IsBusy || IsSessionActive) return;
            int id = BeginBusy("Connecting to Unity services");
            try
            {
                await EnsureSignedInAsync();
                if (id != attempt) return;

                BusyText = "Creating a room";
                Allocation allocation = await RelayService.Instance.CreateAllocationAsync(Mathf.Max(1, maxPlayers - 1));
                if (id != attempt) return;
                string code = await RelayService.Instance.GetJoinCodeAsync(allocation.AllocationId);
                if (id != attempt) return;

                GetTransport().SetRelayServerData(allocation.ToRelayServerData(RelayConnectionType));
                EndBusy();
                BeginSession(SessionKind.Online, code);
                if (!networkManager.StartHost()) LastDisconnectReason = "Couldn't start hosting. See the Console for details.";
            }
            catch (Exception e)
            {
                if (id != attempt) return;
                Debug.LogException(e);
                FailBusy(Describe(e));
            }
        }

        /// <summary>Looks up the host's Relay room by its code, then connects to it.</summary>
        public async void JoinOnline(string rawCode)
        {
            if (IsBusy || IsSessionActive) return;
            string code = NormalizeCode(rawCode);
            if (code.Length == 0)
            {
                LastDisconnectReason = "Type the room code from the host first.";
                return;
            }

            int id = BeginBusy("Connecting to Unity services");
            try
            {
                await EnsureSignedInAsync();
                if (id != attempt) return;

                BusyText = $"Looking for room {code}";
                JoinAllocation allocation = await RelayService.Instance.JoinAllocationAsync(code);
                if (id != attempt) return;

                GetTransport().SetRelayServerData(allocation.ToRelayServerData(RelayConnectionType));
                EndBusy();
                BeginSession(SessionKind.Online, code);
                if (!networkManager.StartClient()) LastDisconnectReason = "Couldn't start the connection. See the Console for details.";
            }
            catch (Exception e)
            {
                if (id != attempt) return;
                Debug.LogException(e);
                FailBusy(Describe(e));
            }
        }

        static async Task EnsureSignedInAsync()
        {
            if (UnityServices.State != ServicesInitializationState.Initialized)
            {
                // Reuse an initialization that is still running; start again if an earlier one failed.
                if (servicesTask == null || servicesTask.IsCompleted)
                {
                    servicesTask = UnityServices.InitializeAsync(new InitializationOptions().SetProfile(AuthProfile));
                }
                await servicesTask;
            }

            if (AuthenticationService.Instance.IsSignedIn) return;
            if (signInTask == null || signInTask.IsCompleted)
            {
                signInTask = AuthenticationService.Instance.SignInAnonymouslyAsync();
            }
            await signInTask;
        }

        /// <summary>Upper-case letters and digits only (so "k7qx 2m" works), capped at <see cref="MaxCodeLength"/>.</summary>
        public static string NormalizeCode(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            var builder = new StringBuilder(raw.Length);
            foreach (char c in raw)
            {
                if (builder.Length >= MaxCodeLength) break;
                if (c < 128 && char.IsLetterOrDigit(c)) builder.Append(char.ToUpperInvariant(c));
            }
            return builder.ToString();
        }

        static string Describe(Exception e)
        {
            if (e is RelayServiceException relay)
            {
                switch (relay.Reason)
                {
                    case RelayExceptionReason.JoinCodeNotFound:
                    case RelayExceptionReason.EntityNotFound:
                    case RelayExceptionReason.AllocationNotFound:
                        return "No open room with that code. Check it, or ask the host to host again for a new code.";
                    case RelayExceptionReason.InvalidRequest:
                    case RelayExceptionReason.InvalidArgument:
                        return "That room code isn't valid. Codes are 6 letters/numbers.";
                    case RelayExceptionReason.InactiveProject:
                    case RelayExceptionReason.Forbidden:
                    case RelayExceptionReason.PaymentRequired:
                        return "Relay isn't enabled for this game's Unity project. Turn it on at cloud.unity.com (Relay), then try again.";
                    case RelayExceptionReason.Unauthorized:
                        return "Couldn't sign in to Unity services. Try again.";
                    case RelayExceptionReason.NetworkError:
                        return "Can't reach Unity's servers. Check your internet connection.";
                    case RelayExceptionReason.RateLimited:
                        return "Too many tries in a row. Wait a few seconds and try again.";
                    case RelayExceptionReason.NoSuitableRelay:
                    case RelayExceptionReason.ServiceUnavailable:
                    case RelayExceptionReason.InternalServerError:
                    case RelayExceptionReason.GatewayTimeout:
                    case RelayExceptionReason.BadGateway:
                        return "Unity's relay service is busy right now. Try again in a minute.";
                    default:
                        return "Relay error: " + relay.Message;
                }
            }
            if (e is AuthenticationException) return "Couldn't sign in to Unity services. Check your internet connection.";
            if (e is ServicesInitializationException) return "Unity services didn't start. Is the project linked in Project Settings > Services?";
            if (e is RequestFailedException) return "Unity services error: " + e.Message;
            return "Error: " + e.Message;
        }

        // ---------------------------------------------------------------- same-PC test (no internet)

        public void HostLocalTest()
        {
            if (IsBusy || IsSessionActive) return;
            try
            {
                GetTransport().SetConnectionData(true, LocalAddress, localTestPort, LocalAddress);
                BeginSession(SessionKind.LocalTest, "");
                if (!networkManager.StartHost()) LastDisconnectReason = $"Couldn't host on port {localTestPort}. Is another copy already hosting?";
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                LastDisconnectReason = Describe(e);
            }
        }

        public void JoinLocalTest()
        {
            if (IsBusy || IsSessionActive) return;
            try
            {
                GetTransport().SetConnectionData(true, LocalAddress, localTestPort);
                BeginSession(SessionKind.LocalTest, "");
                if (!networkManager.StartClient()) LastDisconnectReason = "Couldn't start the connection. See the Console for details.";
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                LastDisconnectReason = Describe(e);
            }
        }

        // ---------------------------------------------------------------- common

        /// <summary>Stops a running session, or abandons a room lookup that is still in progress.</summary>
        public void Cancel()
        {
            attempt++;
            IsBusy = false;
            BusyText = "";
            StopSession();
        }

        public void StopSession()
        {
            if (networkManager != null && (networkManager.IsServer || networkManager.IsClient))
            {
                networkManager.Shutdown();
            }
        }

        int BeginBusy(string text)
        {
            LastDisconnectReason = "";
            IsBusy = true;
            BusyText = text;
            return ++attempt;
        }

        void EndBusy()
        {
            IsBusy = false;
            BusyText = "";
        }

        void FailBusy(string reason)
        {
            EndBusy();
            LastDisconnectReason = reason;
        }

        void BeginSession(SessionKind kind, string code)
        {
            LastDisconnectReason = "";
            Kind = kind;
            JoinCode = code ?? "";
            connectedOnce = false;
            requestedNames.Clear();
            networkManager.NetworkConfig.ConnectionApproval = true;
            // Our name rides along with the connection request (the host reads it in ApprovalCheck).
            networkManager.NetworkConfig.ConnectionData = PlayerProfile.EncodeName(PlayerProfile.SavedName);
        }

        /// <summary>Host: the name a player sent when connecting ("" if none). Each name is handed out once.</summary>
        public string TakeRequestedName(ulong clientId)
        {
            if (!requestedNames.TryGetValue(clientId, out string name)) return "";
            requestedNames.Remove(clientId);
            return name;
        }

        UnityTransport GetTransport()
        {
            var transport = networkManager.NetworkConfig.NetworkTransport as UnityTransport;
            if (transport == null) transport = GetComponent<UnityTransport>();
            if (transport == null)
            {
                throw new InvalidOperationException("No UnityTransport found. Add a UnityTransport component and assign it on the NetworkManager.");
            }
            return transport;
        }

        void ApprovalCheck(NetworkManager.ConnectionApprovalRequest request, NetworkManager.ConnectionApprovalResponse response)
        {
            int connected = networkManager.ConnectedClientsIds.Count;
            if (connected >= maxPlayers)
            {
                response.Approved = false;
                response.Reason = $"Room is full ({maxPlayers} players max).";
                response.Pending = false;
                return;
            }

            response.Approved = true;
            response.CreatePlayerObject = true;
            response.Pending = false;
            requestedNames[request.ClientNetworkId] = PlayerProfile.DecodeName(request.Payload);

            int playerIndex = PlayerController.LowestFreePlayerIndex(null);
            var challenges = ChallengeManager.Instance;
            if (challenges != null && challenges.TryGetSpawnPose(playerIndex, out Vector3 position, out Quaternion rotation))
            {
                response.Position = position;
                response.Rotation = rotation;
            }
        }

        void OnClientConnected(ulong clientId)
        {
            if (!networkManager.IsServer && clientId == networkManager.LocalClientId) connectedOnce = true;
        }

        void OnClientDisconnect(ulong clientId)
        {
            if (networkManager.IsServer)
            {
                requestedNames.Remove(clientId); // left before their player spawned
                return;
            }

            // On a client, this fires for ourselves when we are disconnected/rejected or never got through.
            if (clientId != networkManager.LocalClientId) return;

            string reason = networkManager.DisconnectReason;
            if (!string.IsNullOrEmpty(reason)) LastDisconnectReason = reason;
            else if (connectedOnce) LastDisconnectReason = "Disconnected from the host.";
            else if (Kind == SessionKind.Online) LastDisconnectReason = $"Couldn't reach the host of room {JoinCode}. Ask them to host again and send the new code.";
            else LastDisconnectReason = "No same-PC test host found. Press Host (same-PC test) in another window first.";
        }

        void OnTransportFailure()
        {
            LastDisconnectReason = Kind == SessionKind.Online
                ? "Lost the connection to Unity's relay server. Check your internet, then host/join again."
                : "The network transport failed. See the Console for details.";
        }
    }
}
