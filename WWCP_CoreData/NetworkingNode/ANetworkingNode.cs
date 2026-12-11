/*
 * Copyright (c) 2014-2026 GraphDefined GmbH <achim.friedland@graphdefined.com>
 * This file is part of WWCP Core <https://github.com/OpenChargingCloud/WWCP_Core>
 *
 * Licensed under the Affero GPL license, Version 3.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *     http://www.gnu.org/licenses/agpl.html
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

#region Usings

using System.Net.Security;
using System.Security.Authentication;
using System.Runtime.CompilerServices;
using System.Security.Cryptography.X509Certificates;

using org.GraphDefined.Vanaheimr.Illias;
using org.GraphDefined.Vanaheimr.Hermod;
using org.GraphDefined.Vanaheimr.Hermod.DNS;
using org.GraphDefined.Vanaheimr.Hermod.HTTP;
using org.GraphDefined.Vanaheimr.Hermod.Logging;
using org.GraphDefined.Vanaheimr.Hermod.SSH;
using org.GraphDefined.Vanaheimr.Hermod.WebSocket;

using cloud.charging.open.protocols.WWCP.SSH;
using cloud.charging.open.protocols.WWCP.WebSockets;
using Microsoft.Extensions.Logging;

#endregion

namespace cloud.charging.open.protocols.WWCP.NetworkingNode
{

    #region Common Connection Management

    /// <summary>
    /// A delegate for logging new HTTP WebSocket connections.
    /// </summary>
    /// <param name="Timestamp">The logging timestamp.</param>
    /// <param name="WWCPWebSocketServer">The HTTP WebSocket server.</param>
    /// <param name="NewConnection">The new HTTP WebSocket connection.</param>
    /// <param name="NetworkingNodeId">The sending OCPP networking node/charging station identification.</param>
    /// <param name="NetworkingMode">The networking mode of the new connection.</param>
    /// <param name="SharedSubprotocols">An enumeration of shared HTTP WebSockets subprotocols.</param>
    /// <param name="EventTrackingId">An optional event tracking identification for correlating this request with other events.</param>
    /// <param name="CancellationToken">A token to cancel the processing.</param>
    public delegate Task OnNetworkingNodeNewWebSocketConnectionDelegate (DateTimeOffset                     Timestamp,
                                                                         IWWCPWebSocketServer               WWCPWebSocketServer,
                                                                         WebSocketServerConnection          NewConnection,
                                                                         NetworkingNode_Id                  NetworkingNodeId,
                                                                         NetworkingMode?                    NetworkingMode,
                                                                         IEnumerable<String>                SharedSubprotocols,
                                                                         EventTracking_Id                   EventTrackingId,
                                                                         CancellationToken                  CancellationToken);

    /// <summary>
    /// A delegate for logging a HTTP WebSocket CLOSE message.
    /// </summary>
    /// <param name="Timestamp">The logging timestamp.</param>
    /// <param name="WWCPWebSocketServer">The HTTP WebSocket server.</param>
    /// <param name="Connection">The HTTP WebSocket connection to be closed.</param>
    /// <param name="NetworkingNodeId">The sending OCPP networking node/charging station identification.</param>
    /// <param name="EventTrackingId">An optional event tracking identification for correlating this request with other events.</param>
    /// <param name="StatusCode">The HTTP WebSocket Closing Status Code.</param>
    /// <param name="Reason">An optional HTTP WebSocket closing reason.</param>
    /// <param name="CancellationToken">A token to cancel the processing.</param>
    public delegate Task OnNetworkingNodeCloseMessageReceivedDelegate   (DateTimeOffset                     Timestamp,
                                                                         IWWCPWebSocketServer               WWCPWebSocketServer,
                                                                         WebSocketServerConnection          Connection,
                                                                         NetworkingNode_Id                  NetworkingNodeId,
                                                                         EventTracking_Id                   EventTrackingId,
                                                                         WebSocketFrame.ClosingStatusCode   StatusCode,
                                                                         String?                            Reason,
                                                                         CancellationToken                  CancellationToken);

    /// <summary>
    /// A delegate for logging a closed TCP connection.
    /// </summary>
    /// <param name="Timestamp">The logging timestamp.</param>
    /// <param name="WWCPWebSocketServer">The HTTP WebSocket server.</param>
    /// <param name="Connection">The HTTP WebSocket connection to be closed.</param>
    /// <param name="NetworkingNodeId">The sending OCPP networking node/charging station identification.</param>
    /// <param name="EventTrackingId">An optional event tracking identification for correlating this request with other events.</param>
    /// <param name="Reason">An optional closing reason.</param>
    /// <param name="CancellationToken">A token to cancel the processing.</param>
    public delegate Task OnNetworkingNodeTCPConnectionClosedDelegate    (DateTimeOffset                     Timestamp,
                                                                         IWWCPWebSocketServer               WWCPWebSocketServer,
                                                                         WebSocketServerConnection          Connection,
                                                                         NetworkingNode_Id                  NetworkingNodeId,
                                                                         EventTracking_Id                   EventTrackingId,
                                                                         String?                            Reason,
                                                                         CancellationToken                  CancellationToken);

    /// <summary>
    /// A WebSocket client of a networking node is about to connect for the first time: wired by its kind of
    /// node, and not yet dialled.
    /// </summary>
    /// <param name="Timestamp">The timestamp of the event.</param>
    /// <param name="NetworkingNode">The networking node.</param>
    /// <param name="WebSocketClient">The WebSocket client.</param>
    public delegate void OnNetworkingNodeWebSocketClientConnectingDelegate(DateTimeOffset         Timestamp,
                                                                          AWWCPNetworkingNode    NetworkingNode,
                                                                          IWWCPWebSocketClient   WebSocketClient);

    #endregion

    public abstract class AWWCPNetworkingNode : INetworkingNode
    {

        #region Data

        protected        readonly  HashSet<IWWCPWebSocketServer>                            wwcpWebSocketServers         = [];
        // Replaced on every change, never changed in place - under wwcpWebSocketClientsLock -
        // so that whoever goes through it goes through a list nobody writes to.
        protected                  List<IWWCPWebSocketClient>                               wwcpWebSocketClients         = [];
        private          readonly  Lock                                                     wwcpWebSocketClientsLock     = new();

        private          readonly  List<WWCPSshServer>                                      wwcpSshServers               = [];
        private          readonly  List<WWCPSshClient>                                      wwcpSshClients               = [];

        protected static readonly  TimeSpan                                                 SemaphoreSlimTimeout         = TimeSpan.FromSeconds(5);

        private          readonly  HashSet<SignaturePolicy>                                 signaturePolicies            = [];

        private                    Int64                                                    internalRequestId            = 900000;

        //private          readonly  List<EnqueuedRequest>                                    EnqueuedRequests             = [];


        /// <summary>
        /// The default time span between heartbeat requests.
        /// </summary>
        public           readonly  TimeSpan                                                 DefaultSendHeartbeatsEvery   = TimeSpan.FromSeconds(30);

        protected        readonly  Timer                                                    SendHeartbeatsTimer;

        // 1 while the heartbeats of a tick are being sent - see DoSendHeartbeatsSync.
        private                    Int32                                                    sendingHeartbeats;


        /// <summary>
        /// The default maintenance interval.
        /// </summary>
        public           readonly  TimeSpan                                                 DefaultMaintenanceEvery      = TimeSpan.FromSeconds(1);
        private          readonly  Timer                                                    MaintenanceTimer;

        // 1 while the maintenance of a tick is at work - see DoMaintenanceSync.
        private                    Int32                                                    maintaining;

        //public ConcurrentDictionary<String, List<ComponentConfig>>                          ComponentConfigs             = [];

        public List<UserRole>                                                               UserRoles                    = [];

        private SignerRoleTable? signerRoles;

        /// <summary>
        /// The signer roles of this node: which keys may sign as which of its
        /// roles, as the signed role assignments it was given (white paper
        /// "Signed OCPP Messages and Signer Roles", chapter 6). A node that
        /// is built again, or two nodes of one program, are given the table
        /// of whoever keeps it.
        /// </summary>
        public SignerRoleTable SignerRoles
        {

            get
            {

                if (signerRoles is null)
                    SignerRoles = new SignerRoleTable(role => null);

                return signerRoles!;

            }

            set
            {

                if (signerRoles is not null)
                    signerRoles.OnChanged -= TellOfSignerRolesChange;

                signerRoles            = value;
                signerRoles.OnChanged += TellOfSignerRolesChange;

            }

        }

        /// <summary>
        /// Something about the signer roles or the policy table of this node was changed.
        /// </summary>
        public event Action<SignerRoleTableChange>? OnSignerRolesChanged;

        private void TellOfSignerRolesChange(SignerRoleTableChange Change)
            => OnSignerRolesChanged?.Invoke(Change);

        private DateTimeOffset lastRoutesBroadcast = Timestamp.Now;

        #endregion

        #region Properties

        /// <summary>
        /// The sender identification.
        /// </summary>
        String IEventSender.Id
            => Id.ToString();

        /// <summary>
        /// The unique identification of this networking node.
        /// </summary>
        public NetworkingNode_Id           Id                          { get; }

        /// <summary>
        /// An optional multi-language networking node description.
        /// </summary>
        [Optional]
        public I18NString?                 Description                 { get; }

        /// <summary>
        /// The clock this networking node reads the time from.
        /// </summary>
        public TimeProvider                Clock                       { get; }

        /// <summary>
        /// The current time, as this networking node sees it.
        /// </summary>
        public DateTimeOffset              Now
            => Clock.GetUtcNow();



        public CustomData                  CustomData                  { get; }







        /// <summary>
        /// Disable all heartbeats.
        /// </summary>
        public Boolean                     DisableSendHeartbeats       { get; set; }

        /// <summary>
        /// The time span between heartbeat requests.
        /// </summary>
        public TimeSpan                    SendHeartbeatsEvery         { get; set; }






        /// <summary>
        /// Disable all maintenance tasks.
        /// </summary>
        public Boolean                     DisableMaintenanceTasks     { get; set; } = true;

        /// <summary>
        /// The maintenance interval.
        /// </summary>
        public TimeSpan                    MaintenanceEvery            { get; }


        public IDNSClient                  DNSClient                   { get; }

        public HTTPExtAPI?                 HTTPExtAPI                  { get; }


        public String? ClientCloseMessage
            => "Bye!";


        public IEnumerable<IWWCPWebSocketClient> WWCPWebSocketClients
            => wwcpWebSocketClients;

        public IEnumerable<IWWCPWebSocketServer> WWCPWebSocketServers
            => wwcpWebSocketServers;

        /// <summary>
        /// The SSH subsystems this node serves other networking nodes on.
        /// </summary>
        public IEnumerable<WWCPSshServer> WWCPSshServers
        {
            get
            {
                lock (wwcpSshServers)
                    return [.. wwcpSshServers];
            }
        }

        /// <summary>
        /// The SSH connections this node keeps up to other networking nodes.
        /// </summary>
        public IEnumerable<WWCPSshClient> WWCPSshClients
        {
            get
            {
                lock (wwcpSshClients)
                    return [.. wwcpSshClients];
            }
        }

        /// <summary>
        /// The connections this node keeps up to other networking nodes, over whatever transport.
        /// </summary>
        public IEnumerable<IWWCPClient> WWCPClients
            => [.. WWCPWebSocketClients, .. WWCPSshClients];

        /// <summary>
        /// The servers other networking nodes connect to, over whatever transport.
        /// </summary>
        public IEnumerable<IWWCPServer> WWCPServers
            => [.. WWCPWebSocketServers, .. WWCPSshServers];

        /// <summary>
        /// Routing of messages.
        /// </summary>
        public Routing                      Routing                   { get; }

        /// <summary>
        /// How every WebSocket client this node connects comes back when its
        /// connection cannot be made or is lost - given to each before its
        /// first attempt, unless it carries a policy of its own; null, the
        /// default, for clients that stay away.
        /// </summary>
        /// <remarks>
        /// Before the first attempt, because that is the one thing a caller
        /// cannot do from outside: the client is made and connected inside
        /// ConnectWebSocketClient, and one whose first attempt failed has
        /// ended - a policy set on it afterwards is never asked. A charging
        /// station started while its CSMS was down had no way to reach it
        /// later.
        /// </remarks>
        public WebSocketClientReconnectPolicy?  ReconnectPolicy       { get; set; }


        public WebSocketServer?             ControlWebSocketServer    { get; private set; }

        #endregion

        #region Events

        /// <summary>
        /// An event sent whenever a WebSocket client of this node is about to connect for the first time:
        /// where whoever runs the node gives it what it keeps for its endpoint, such as the continuity token
        /// of its last connection there (white paper "EVQI Transport", section 12.5). Its reconnects keep
        /// what it was given.
        /// </summary>
        public event OnNetworkingNodeWebSocketClientConnectingDelegate?  OnWebSocketClientConnecting;

        #region WebSocket Server

        /// <summary>
        /// An event sent whenever the HTTP WebSocket server started.
        /// </summary>
        public event OnServerStartedDelegate?                         OnWebSocketServerStarted;

        // Some of the events of the WebSocket server below are not raised by this node.
#pragma warning disable CS0067

        /// <summary>
        /// An event sent whenever a new TCP connection was accepted.
        /// </summary>
        public event OnValidateTCPConnectionDelegate?                 OnValidateTCPConnection;

        /// <summary>
        /// An event sent whenever a new TCP connection was accepted.
        /// </summary>
        public event OnNewTCPConnectionDelegate?                      OnNewWebSocketTCPConnection;

        /// <summary>
        /// An event sent whenever a HTTP request was received.
        /// </summary>
        public event HTTPRequestLogDelegate?                          OnHTTPRequest;

        /// <summary>
        /// An event sent whenever the HTTP headers of a new web socket connection
        /// need to be validated or filtered by an upper layer application logic.
        /// </summary>
        public event OnValidateWebSocketConnectionDelegate?           OnValidateWebSocketConnection;

        /// <summary>
        /// An event sent whenever the HTTP connection switched successfully to web socket.
        /// </summary>
        public event OnNewWebSocketConnectionDelegate?                OnNewWebSocketServerConnection;

        /// <summary>
        /// An event sent whenever a reponse to a HTTP request was sent.
        /// </summary>
        public event HTTPResponseLogDelegate?                         OnHTTPResponse;

        /// <summary>
        /// An event sent whenever a web socket close frame was received.
        /// </summary>
        public event OnWebSocketServerCloseMessageReceivedDelegate?   OnWebSocketServerCloseMessageReceived;

        /// <summary>
        /// An event sent whenever a TCP connection was closed.
        /// </summary>
        public event OnTCPConnectionClosedDelegate?                   OnWebSocketServerTCPConnectionClosed;

#pragma warning restore CS0067

        /// <summary>
        /// An event sent whenever the HTTP WebSocket server stopped.
        /// </summary>
        public event OnServerStoppedDelegate?                         OnWebSocketServerStopped;

        #endregion

        #region Generic JSON Messages

        /// <summary>
        /// An event sent whenever a JSON message was sent.
        /// </summary>
        public event OnWebSocketServerJSONMessageSentDelegate?        OnJSONMessageSent;

        /// <summary>
        /// An event sent whenever a JSON message was received.
        /// </summary>
        public event OnWebSocketServerJSONMessageReceivedDelegate?    OnJSONMessageReceived;

        #endregion

        #region Generic CBOR Messages

        /// <summary>
        /// An event sent whenever a CBOR message was sent.
        /// </summary>
        public event OnWebSocketServerCBORMessageSentDelegate?        OnCBORMessageSent;

        /// <summary>
        /// An event sent whenever a CBOR message was received.
        /// </summary>
        public event OnWebSocketServerCBORMessageReceivedDelegate?    OnCBORMessageReceived;

        #endregion

        #endregion

        #region Constructor(s)

        /// <summary>
        /// Create a new networking node for testing.
        /// </summary>
        /// <param name="Id">The unique identification of this networking node.</param>
        public AWWCPNetworkingNode(NetworkingNode_Id  Id,
                                   I18NString?        Description                 = null,
                                   CustomData?        CustomData                  = null,

                                   SignaturePolicy?   SignaturePolicy             = null,
                                   SignaturePolicy?   ForwardingSignaturePolicy   = null,

                                   HTTPExtAPI?        HTTPExtAPI                  = null,
                                   WebSocketServer?   ControlWebSocketServer      = null,

                                   Boolean            DisableSendHeartbeats       = false,
                                   TimeSpan?          SendHeartbeatsEvery         = null,
                                   TimeSpan?          DefaultRequestTimeout       = null,

                                   Boolean            DisableMaintenanceTasks     = false,
                                   TimeSpan?          MaintenanceEvery            = null,
                                   IDNSClient?        DNSClient                   = null,

                                   TimeProvider?      Clock                       = null)

        {

            this.Clock = Clock ?? Timestamp.Provider;


            if (Id.IsNullOrEmpty)
                throw new ArgumentNullException(nameof(Id), "The given networking node identification must not be null or empty!");

            this.Id                       = Id;
            this.Description              = Description;
            this.CustomData               = CustomData       ?? new CustomData(Vendor_Id.GraphDefined);

            this.DNSClient                = DNSClient        ?? new DNSClient(SearchForIPv6DNSServers: false);

            this.Routing                  = new Routing(this);

            this.HTTPExtAPI               = HTTPExtAPI;
            this.ControlWebSocketServer   = ControlWebSocketServer;

            this.DisableSendHeartbeats    = DisableSendHeartbeats;
            this.SendHeartbeatsEvery      = SendHeartbeatsEvery   ?? DefaultSendHeartbeatsEvery;
            this.SendHeartbeatsTimer      = new Timer(
                                                DoSendHeartbeatsSync,
                                                null,
                                                this.SendHeartbeatsEvery,
                                                this.SendHeartbeatsEvery
                                            );

            this.DisableMaintenanceTasks  = DisableMaintenanceTasks;
            this.MaintenanceEvery         = MaintenanceEvery ?? DefaultMaintenanceEvery;
            this.MaintenanceTimer         = new Timer(
                                                DoMaintenanceSync,
                                                null,
                                                this.MaintenanceEvery,
                                                this.MaintenanceEvery
                                            );

        }

        #endregion


        #region ConnectWebSocketClient(...)

        public async Task<HTTPResponse> ConnectWebSocketClient(URL                                                             RemoteURL,
                                                               I18NString?                                                     Description                      = null,

                                                               NetworkingMode?                                                 NetworkingMode                   = null,
                                                               NetworkingNode_Id?                                              NextHopNetworkingNodeId          = null,
                                                               IEnumerable<NetworkingNode_Id>?                                 RoutingNetworkingNodeIds         = null,

                                                               HTTPHostname?                                                   VirtualHostname                  = null,
                                                               String?                                                         HTTPUserAgent                    = null,
                                                               IHTTPAuthentication?                                            HTTPAuthentication               = null,
                                                               IEnumerable<String>?                                            SecWebSocketProtocols            = null,
                                                               TimeSpan?                                                       RequestTimeout                   = null,

                                                               Boolean                                                         DisableWebSocketPings            = false,
                                                               TimeSpan?                                                       WebSocketPingEvery               = null,
                                                               TimeSpan?                                                       SlowNetworkSimulationDelay       = null,

                                                               Boolean                                                         DisableMaintenanceTasks          = false,
                                                               TimeSpan?                                                       MaintenanceEvery                 = null,

                                                               String?                                                         TLSHostname                      = null,
                                                               RemoteTLSServerCertificateValidationHandler<IWebSocketClient>?  RemoteCertificateValidator       = null,
                                                               LocalCertificateSelectionHandler?                               LocalCertificateSelector         = null,
                                                               IEnumerable<X509Certificate2>?                                  ClientCertificates               = null,
                                                               SslStreamCertificateContext?                                    ClientCertificateContext         = null,
                                                               IEnumerable<X509Certificate2>?                                  ClientCertificateChain           = null,
                                                               SslProtocols?                                                   TLSProtocols                     = null,
                                                               CipherSuitesPolicy?                                             CipherSuitesPolicy               = null,
                                                               X509ChainPolicy?                                                CertificateChainPolicy           = null,
                                                               X509RevocationMode?                                             CertificateRevocationCheckMode   = null,
                                                               Boolean?                                                        EnforceTLS                       = null,
                                                               IEnumerable<SslApplicationProtocol>?                            ApplicationProtocols             = null,
                                                               Boolean?                                                        AllowRenegotiation               = null,
                                                               Boolean?                                                        AllowTLSResume                   = null,
                                                               TOTPConfig?                                                     TOTPConfig                       = null,
                                                               String?                                                         TOTPLogin                        = null,

                                                               IPVersionPreference?                                            IPVersionPreference              = null,
                                                               TimeSpan?                                                       ConnectTimeout                   = null,
                                                               TimeSpan?                                                       ReceiveTimeout                   = null,
                                                               TimeSpan?                                                       SendTimeout                      = null,
                                                               TransmissionRetryDelayDelegate?                                 TransmissionRetryDelay           = null,
                                                               UInt16?                                                         MaxNumberOfRetries               = null,
                                                               UInt32?                                                         InternalBufferSize               = null,

                                                               Boolean?                                                        DisableLogging                   = null,
                                                               String?                                                         LoggingPath                      = null,
                                                               String                                                          LoggingContext                   = "logcontext", //CPClientLogger.DefaultContext,
                                                               LogfileCreatorDelegate?                                         LogfileCreator                   = null,
                                                               HTTPClientLogger?                                               HTTPLogger                       = null,

                                                               IDNSClient?                                                     DNSClient                        = null,
                                                               ILogger<ATLSClient>?                                            Logger                           = null,
                                                               ILoggerFactory?                                                 LoggerFactory                    = null,

                                                               EventTracking_Id?                                               EventTrackingId                  = null,
                                                               CancellationToken                                               CancellationToken                = default,
                                                               TimeSpan?                                                       HandshakeTimeout                 = null)

            => await ConnectWebSocketClient(
                         new WWCPWebSocketClient(

                             this,
                             RemoteURL,
                             Description,

                             NetworkingMode,

                             VirtualHostname,
                             HTTPUserAgent,
                             HTTPAuthentication,
                             SecWebSocketProtocols,
                             RequestTimeout,

                             DisableWebSocketPings,
                             WebSocketPingEvery,
                             SlowNetworkSimulationDelay,

                             DisableMaintenanceTasks,
                             MaintenanceEvery,

                             TLSHostname,
                             RemoteCertificateValidator,
                             LocalCertificateSelector,
                             ClientCertificates,
                             ClientCertificateContext,
                             ClientCertificateChain,
                             TLSProtocols,
                             CipherSuitesPolicy,
                             CertificateChainPolicy,
                             CertificateRevocationCheckMode,
                             EnforceTLS,
                             ApplicationProtocols,
                             AllowRenegotiation,
                             AllowTLSResume,
                             TOTPConfig,
                             TOTPLogin,

                             IPVersionPreference,
                             ConnectTimeout,
                             ReceiveTimeout,
                             SendTimeout,
                             TransmissionRetryDelay,
                             MaxNumberOfRetries,
                             InternalBufferSize,

                             DisableLogging,
                             LoggingPath,
                             LoggingContext,
                             LogfileCreator,
                             HTTPLogger,

                             DNSClient,
                             Logger,
                             LoggerFactory

                         ),

                         NextHopNetworkingNodeId,
                         RoutingNetworkingNodeIds,
                         EventTrackingId,
                         CancellationToken,
                         HandshakeTimeout

                     );



        public async Task<HTTPResponse> ConnectWebSocketClient(WWCPWebSocketClient              wwcpWebSocketClient,

                                                               NetworkingNode_Id?               NextHopNetworkingNodeId    = null,
                                                               IEnumerable<NetworkingNode_Id>?  RoutingNetworkingNodeIds   = null,

                                                               EventTracking_Id?                EventTrackingId            = null,
                                                               CancellationToken                CancellationToken          = default,
                                                               TimeSpan?                        HandshakeTimeout           = null)
        {

            lock (wwcpWebSocketClientsLock)
                wwcpWebSocketClients = [.. wwcpWebSocketClients, wwcpWebSocketClient];

            // Before the first attempt, so that a first attempt that fails is one
            // the client comes back from - see ReconnectPolicy.
            wwcpWebSocketClient.ReconnectPolicy ??= ReconnectPolicy;

            // Wired by the kind of node before it connects, so that what the far
            // end says the moment it has accepted the connection is heard.
            WireWebSocketClient(wwcpWebSocketClient);

            // Then whoever runs the node: what it keeps for the endpoint. A handler that throws costs the
            // client nothing but what it would have been given.
            if (OnWebSocketClientConnecting is not null)
            {
                foreach (var handler in OnWebSocketClientConnecting.GetInvocationList().Cast<OnNetworkingNodeWebSocketClientConnectingDelegate>())
                {
                    try
                    {
                        handler(Timestamp.Now, this, wwcpWebSocketClient);
                    }
                    catch (Exception e)
                    {
                        DebugX.LogException(e, nameof(OnWebSocketClientConnecting));
                    }
                }
            }

            // Who the server is, and how to reach it, is written down the moment it
            // has accepted the upgrade and before the first frame from it is read -
            // and again for the connection every reconnect opens. Written down once
            // Connect had returned, a request the server sent at once was read before
            // this node knew whom it came from or how to answer it.
            wwcpWebSocketClient.OnWebSocketConnectionAccepted += (timestamp, client, connection, httpResponse, cancellationToken) => {

                if (NextHopNetworkingNodeId is not null)
                {

                    connection.TryAddCustomData(
                        WebSocketKeys.NetworkingNodeId,
                        NextHopNetworkingNodeId
                    );

                    Routing.AddOrUpdateStaticRouting(
                        NextHopNetworkingNodeId.Value,
                        wwcpWebSocketClient,
                        0,
                        1,
                        Timestamp.Now
                    );

                }

                if (RoutingNetworkingNodeIds is not null && RoutingNetworkingNodeIds.Any())
                    Routing.AddOrUpdateStaticRouting(
                        RoutingNetworkingNodeIds,
                        wwcpWebSocketClient,
                        0,
                        1,
                        Timestamp.Now
                    );

                return Task.CompletedTask;

            };

            // And taken away again when the connection ends: by a close frame, by a
            // socket closed underneath or by pings no longer answered - all of which
            // the client reports as a close received - or because this node hung up.
            // A route left behind handed messages to a client with nowhere to send
            // them, and with two connections to one name it could outlive the one
            // that is still there. The next connection writes it down anew.
            wwcpWebSocketClient.OnCloseMessageReceived += (timestamp, client, connection, frame, eventTrackingId, statusCode, reason, cancellationToken) => {
                Routing.RemoveStaticRouting(wwcpWebSocketClient);
                return Task.CompletedTask;
            };

            wwcpWebSocketClient.OnCloseMessageSent     += (timestamp, client, connection, frame, eventTrackingId, statusCode, reason, sentStatus, cancellationToken) => {
                Routing.RemoveStaticRouting(wwcpWebSocketClient);
                return Task.CompletedTask;
            };

            var connectResponse = await wwcpWebSocketClient.Connect(
                                            EventTrackingId:      EventTrackingId ?? EventTracking_Id.New,
                                            RequestTimeout:       wwcpWebSocketClient.RequestTimeout,
                                            MaxNumberOfRetries:   wwcpWebSocketClient.MaxNumberOfRetries,
                                            HTTPRequestBuilder:   (httpRequestBuilder) => {
                                                                      if (wwcpWebSocketClient.NetworkingMode == NetworkingMode.OverlayNetwork)
                                                                          httpRequestBuilder.SetHeaderField(WebSocketKeys.X_WWCP_NetworkingMode, wwcpWebSocketClient.NetworkingMode.ToString());
                                                                      // How long the opening handshake may take to be answered: Hermod's
                                                                      // own deadline (5 s) unless one is given here.
                                                                      if (HandshakeTimeout.HasValue)
                                                                          httpRequestBuilder.Timeout = HandshakeTimeout.Value;
                                                                  },
                                            CancellationToken:    CancellationToken
                                        );

            return connectResponse.Item2;

        }

        #endregion

        #region ConnectSshClient(SshClient, NextHopNetworkingNodeId = null, RoutingNetworkingNodeIds = null, CancellationToken = default)

        /// <summary>
        /// Keep up a connection to another networking node over an SSH subsystem, as
        /// <see cref="ConnectWebSocketClient(WWCPWebSocketClient, NetworkingNode_Id?, IEnumerable{NetworkingNode_Id}?, EventTracking_Id?, CancellationToken)"/>
        /// does over an HTTP WebSocket: who is at the other end, and who is reached through it, is written
        /// down for every connection the client makes - the first one, and every reconnect - before its first
        /// message is read.
        /// </summary>
        /// <param name="SshClient">The client.</param>
        /// <param name="NextHopNetworkingNodeId">The networking node at the other end.</param>
        /// <param name="RoutingNetworkingNodeIds">The networking nodes reached through it.</param>
        /// <param name="CancellationToken">A cancellation token.</param>
        /// <returns>The connection made. A failure is thrown - and, with a reconnect policy, tried again in the background.</returns>
        public Task<SshMessageConnection> ConnectSshClient(WWCPSshClient                    SshClient,
                                                           NetworkingNode_Id?               NextHopNetworkingNodeId    = null,
                                                           IEnumerable<NetworkingNode_Id>?  RoutingNetworkingNodeIds   = null,
                                                           CancellationToken                CancellationToken          = default)
        {

            lock (wwcpSshClients)
                wwcpSshClients.Add(SshClient);

            // Wired by the kind of node before it connects, as a WebSocket client is.
            WireSshClient(SshClient);

            var routingNetworkingNodeIds = RoutingNetworkingNodeIds?.ToArray() ?? [];

            // Before anyone hears of the connection: written down in a handler of OnConnected, one subscribed
            // before this was told of it without whom it reaches, and found no route through it.
            SshClient.OnConnectionAccepted += (timestamp, transport, connection, networkingNodeId, networkingMode, eventTrackingId, cancellationToken) => {

                if (NextHopNetworkingNodeId.HasValue)
                {

                    connection.TryAddCustomData(
                        WebSocketKeys.NetworkingNodeId,
                        NextHopNetworkingNodeId.Value
                    );

                    Routing.AddOrUpdateStaticRouting(
                        NextHopNetworkingNodeId.Value,
                        SshClient,
                        0,
                        1,
                        Timestamp.Now
                    );

                }

                if (routingNetworkingNodeIds.Length > 0)
                    Routing.AddOrUpdateStaticRouting(
                        routingNetworkingNodeIds,
                        SshClient,
                        0,
                        1,
                        Timestamp.Now
                    );

                return Task.CompletedTask;

            };

            // Taken away again when the connection ends, as over a WebSocket.
            SshClient.OnConnectionClosed += (timestamp, transport, connection, networkingNodeId, close, cancellationToken) => {
                Routing.RemoveStaticRouting(SshClient);
                return Task.CompletedTask;
            };

            return SshClient.Connect(CancellationToken);

        }

        #endregion

        #region DisconnectClient(Client, Reason = null, EventTrackingId = null)

        /// <summary>
        /// Let go of a connection this node keeps up to another networking node, for good: the node
        /// forgets it - it is no longer among <see cref="WWCPWebSocketClients"/>, <see cref="WWCPSshClients"/>
        /// or <see cref="WWCPClients"/> - the routes through it go, and it is closed and connects no more.
        /// </summary>
        /// <remarks>
        /// A client closed by itself stays the node's, so that it can come back. A node that connects anew -
        /// another address, another back end, after one that could not be reached - lets go of the client
        /// it connected with before with this; otherwise it kept every client it ever connected with.
        /// </remarks>
        /// <param name="Client">The client.</param>
        /// <param name="Reason">An optional reason, sent with the close.</param>
        /// <param name="EventTrackingId">An optional event tracking identification for correlating this request with other events.</param>
        /// <returns>Whether the client was one of this node's. One that was not is closed all the same.</returns>
        public async Task<Boolean> DisconnectClient(IWWCPClient        Client,
                                                    String?            Reason            = null,
                                                    EventTracking_Id?  EventTrackingId   = null)
        {

            var wasOne = false;

            switch (Client)
            {

                case IWWCPWebSocketClient webSocketClient:
                    lock (wwcpWebSocketClientsLock)
                    {
                        wasOne = wwcpWebSocketClients.Contains(webSocketClient);
                        if (wasOne)
                            wwcpWebSocketClients = [.. wwcpWebSocketClients.Where(client => !ReferenceEquals(client, webSocketClient))];
                    }
                    break;

                case WWCPSshClient sshClient:
                    lock (wwcpSshClients)
                        wasOne = wwcpSshClients.Remove(sshClient);
                    break;

            }

            // Unwired as it was wired - by the kind of node, once it is no
            // longer one of this node's.
            if (wasOne)
                switch (Client)
                {
                    case IWWCPWebSocketClient webSocketClient: UnwireWebSocketClient(webSocketClient); break;
                    case WWCPSshClient        sshClient:       UnwireSshClient       (sshClient);       break;
                }

            Routing.RemoveStaticRouting(Client);

            switch (Client)
            {

                // Closed, it connects no more - a close cancels its reconnects, and its
                // attempts to get through at all - and its policy goes as well.
                case org.GraphDefined.Vanaheimr.Hermod.WebSocket.WebSocketClient webSocketClient:
                    webSocketClient.ReconnectPolicy = null;
                    await webSocketClient.Close(
                              org.GraphDefined.Vanaheimr.Hermod.WebSocket.WebSocketFrame.ClosingStatusCode.NormalClosure,
                              Reason,
                              EventTrackingId
                          );
                    break;

                // Closed, it connects no more.
                case WWCPSshClient sshClient:
                    await sshClient.Close(
                              org.GraphDefined.Vanaheimr.Hermod.Messaging.MessageCloseCode.NormalClosure,
                              Reason
                          );
                    break;

            }

            return wasOne;

        }

        #endregion

        #region AttachSshServer (SshServer)

        /// <summary>
        /// Serve other networking nodes over an SSH subsystem: each one is routed to over its connection from
        /// the moment it was welcomed, before its first message is read. The SSH server that listens is not
        /// this node's: hand <see cref="WWCPSshServer.Handler"/> to its SshServerOptions.Subsystems.
        /// </summary>
        /// <param name="SshServer">The server of the subsystem.</param>
        public WWCPSshServer AttachSshServer(WWCPSshServer SshServer)
        {

            lock (wwcpSshServers)
                wwcpSshServers.Add(SshServer);

            // Wired by the kind of node, as a WebSocket server is.
            WireSshServer(SshServer);

            SshServer.OnNetworkingNodeConnectionAccepted += (timestamp, transport, connection, networkingNodeId, networkingMode, eventTrackingId, cancellationToken) => {

                // A newer connection of the same networking node replaces the older one: the server has
                // put it in its place, and the route stays the server.
                if (networkingNodeId.HasValue)
                    Routing.AddOrUpdateStaticRouting(
                        DestinationId:    networkingNodeId.Value,
                        WebSocketServer:  SshServer,
                        Priority:         0,
                        Timestamp:        timestamp
                    );

                return Task.CompletedTask;

            };

            return SshServer;

        }

        #endregion

        #region DetachSshServer (SshServer)

        /// <summary>
        /// An SSH server this node no longer has: unwired by the kind of node,
        /// so that a server handed on to another node is no longer heard here.
        /// The subsystem is not this node's to stop; whoever made it lets go of
        /// it.
        /// </summary>
        /// <param name="SshServer">An SSH server of this node.</param>
        /// <returns>Whether this node had it.</returns>
        public Boolean DetachSshServer(WWCPSshServer SshServer)
        {

            Boolean wasOne;

            lock (wwcpSshServers)
                wasOne = wwcpSshServers.Remove(SshServer);

            if (wasOne)
                UnwireSshServer(SshServer);

            return wasOne;

        }

        #endregion


        #region AddOrUpdateHTTPBasicAuth(NetworkingNodeId, Password)

        /// <summary>
        /// Add the given HTTP Basic Authentication password for the given networking node.
        /// </summary>
        /// <param name="NetworkingNodeId">The unique identification of the networking node.</param>
        /// <param name="Password">The password of the networking node.</param>
        public void AddOrUpdateHTTPBasicAuth(NetworkingNode_Id  NetworkingNodeId,
                                             String             Password)
        {

            foreach (var webSocketServer in wwcpWebSocketServers)
            {
                webSocketServer.AddOrUpdateHTTPBasicAuth(NetworkingNodeId.ToString(), Password);
            }

        }

        #endregion

        #region RemoveHTTPBasicAuth(NetworkingNodeId)

        /// <summary>
        /// Remove the given HTTP Basic Authentication for the given networking node.
        /// </summary>
        /// <param name="NetworkingNodeId">The unique identification of the networking node.</param>
        public void RemoveHTTPBasicAuth(NetworkingNode_Id NetworkingNodeId)
        {

            foreach (var webSocketServer in wwcpWebSocketServers)
            {
                webSocketServer.RemoveHTTPBasicAuth(NetworkingNodeId.ToString());
            }

        }

        #endregion


        #region DetachWebSocketServer(WebSocketServer)

        /// <summary>
        /// A WebSocket server this node no longer has: it is not stopped again
        /// when the node is (see Stop), and it is unwired by the kind of node, so
        /// that a server handed on to another node is no longer heard here.
        /// Whoever made it lets go of it - and detaches it first, as a server
        /// that was let go of cannot be stopped.
        /// </summary>
        /// <param name="WebSocketServer">A WebSocket server of this node.</param>
        /// <returns>Whether this node had it.</returns>
        public Boolean DetachWebSocketServer(IWWCPWebSocketServer WebSocketServer)
        {

            if (!wwcpWebSocketServers.Remove(WebSocketServer))
                return false;

            UnwireWebSocketServer(WebSocketServer);

            return true;

        }

        #endregion

        #region (protected virtual) WireWebSocketClient(WebSocketClient) / WireSshClient(SshClient) / WireSshServer(SshServer)

        /// <summary>
        /// Wire a WebSocket client of this node, before it connects: where a kind
        /// of node hears what comes in over it - nothing, here.
        /// </summary>
        /// <param name="WebSocketClient">The WebSocket client.</param>
        protected virtual void WireWebSocketClient(IWWCPWebSocketClient WebSocketClient)
        { }

        /// <summary>
        /// Wire an SSH client of this node, before it connects: where a kind of
        /// node hears what comes in over it - nothing, here.
        /// </summary>
        /// <param name="SshClient">The SSH client.</param>
        protected virtual void WireSshClient(WWCPSshClient SshClient)
        { }

        /// <summary>
        /// Wire an SSH server of this node, as it is attached: where a kind of
        /// node hears what comes in over it - nothing, here.
        /// </summary>
        /// <param name="SshServer">The SSH server.</param>
        protected virtual void WireSshServer(WWCPSshServer SshServer)
        { }

        #endregion

        #region (protected virtual) UnwireWebSocketServer(WebSocketServer) / UnwireWebSocketClient(WebSocketClient) / UnwireSshClient(SshClient) / UnwireSshServer(SshServer)

        // What a kind of node wired in Wire... it unwires here: a server or a
        // client that is no longer this node's - detached, or disconnected for
        // good - is no longer heard by it. Otherwise a server handed on to
        // another node is heard, and answered, twice.

        /// <summary>
        /// Unwire a WebSocket server detached from this node - nothing, here.
        /// </summary>
        /// <param name="WebSocketServer">The WebSocket server.</param>
        protected virtual void UnwireWebSocketServer(IWWCPWebSocketServer WebSocketServer)
        { }

        /// <summary>
        /// Unwire a WebSocket client this node let go of - nothing, here.
        /// </summary>
        /// <param name="WebSocketClient">The WebSocket client.</param>
        protected virtual void UnwireWebSocketClient(IWWCPWebSocketClient WebSocketClient)
        { }

        /// <summary>
        /// Unwire an SSH client this node let go of - nothing, here.
        /// </summary>
        /// <param name="SshClient">The SSH client.</param>
        protected virtual void UnwireSshClient(WWCPSshClient SshClient)
        { }

        /// <summary>
        /// Unwire an SSH server detached from this node - nothing, here.
        /// </summary>
        /// <param name="SshServer">The SSH server.</param>
        protected virtual void UnwireSshServer(WWCPSshServer SshServer)
        { }

        #endregion

        #region (protected virtual) WireWebSocketServer(WebSocketServer)

        protected virtual void WireWebSocketServer(IWWCPWebSocketServer WebSocketServer)
        {

            wwcpWebSocketServers.Add(WebSocketServer);


            WebSocketServer.OnJSONMessageSent += (timestamp,
                                                  server,
                                                  connection,
                                                  eventTrackingId,
                                                  messageTimestamp,
                                                  jsonMessage,
                                                  sentStatus,
                                                  cancellationToken) =>

                LogEvent(
                    OnJSONMessageSent,
                    loggingDelegate => loggingDelegate.Invoke(
                         timestamp,
                         server,
                         connection,
                         eventTrackingId,
                         messageTimestamp,
                         jsonMessage,
                         sentStatus,
                         cancellationToken
                    )
                );

            WebSocketServer.OnJSONMessageReceived += (timestamp,
                                                      server,
                                                      connection,
                                                      eventTrackingId,
                                                      messageTimestamp,
                                                      sourceNodeId,
                                                      jsonMessage,
                                                      cancellationToken) =>

                LogEvent(
                    OnJSONMessageReceived,
                    loggingDelegate => loggingDelegate.Invoke(
                         timestamp,
                         server,
                         connection,
                         eventTrackingId,
                         messageTimestamp,
                         sourceNodeId,
                         jsonMessage,
                         cancellationToken
                    )
                );

            WebSocketServer.OnCBORMessageSent += (timestamp,
                                                  server,
                                                  connection,
                                                  messageTimestamp,
                                                  eventTrackingId,
                                                  cborMessage,
                                                  sentStatus,
                                                  cancellationToken) =>

                LogEvent(
                    OnCBORMessageSent,
                    loggingDelegate => loggingDelegate.Invoke(
                         timestamp,
                         server,
                         connection,
                         messageTimestamp,
                         eventTrackingId,
                         cborMessage,
                         sentStatus,
                         cancellationToken
                    )
                );

            WebSocketServer.OnCBORMessageReceived += (timestamp,
                                                      server,
                                                      connection,
                                                      messageTimestamp,
                                                      eventTrackingId,
                                                      sourceNodeId,
                                                      cborMessage,
                                                      cancellationToken) =>

                LogEvent(
                    OnCBORMessageReceived,
                    loggingDelegate => loggingDelegate.Invoke(
                         timestamp,
                         server,
                         connection,
                         messageTimestamp,
                         eventTrackingId,
                         sourceNodeId,
                         cborMessage,
                         cancellationToken
                    )
                );


            #region OnWebSocketServerStarted

            WebSocketServer.OnServerStarted += (timestamp,
                                                server,
                                                eventTrackingId,
                                                cancellationToken) =>

                LogEvent(
                    OnWebSocketServerStarted,
                    loggingDelegate => loggingDelegate.Invoke(
                         timestamp,
                         server,
                         eventTrackingId,
                         cancellationToken
                    )
                );

            #endregion

            #region OnNewWebSocketTCPConnection

            WebSocketServer.OnNewTCPConnection += (timestamp,
                                                   webSocketServer,
                                                   newTCPConnection,
                                                   eventTrackingId,
                                                   cancellationToken) => Task.WhenAll(

                LogEvent(
                    OnNewWebSocketTCPConnection,
                    loggingDelegate => loggingDelegate.Invoke(
                         timestamp,
                         webSocketServer,
                         newTCPConnection,
                         eventTrackingId,
                         cancellationToken
                    )
                ),

                ControlWebSocketServer?.BroadcastTextMessage(
                    "OnNewTCPConnection",
                    eventTrackingId,
                    cancellationToken
                ) ?? Task.CompletedTask

            );

            #endregion

            // Failed (Charging Station) Authentication

            #region OnNetworkingNodeWebSocketConnectionAccepted

            // Routed to from the moment its connection is accepted, before the 101
            // is sent, and not from the moment the networking node has it: a
            // request sent to it right after it has connected used to find it
            // unknown to the routing, and came back UnknownClient.
            WebSocketServer.OnNetworkingNodeWebSocketConnectionAccepted += async (timestamp,
                                                                                  webSocketServer,
                                                                                  newConnection,
                                                                                  networkingNodeId,
                                                                                  networkingMode,
                                                                                  sharedSubprotocols,
                                                                                  eventTrackingId,
                                                                                  cancellationToken) => {

                //// A new connection from the same networking node/charging station will replace the older one!
                if (webSocketServer is IWWCPWebSocketServer wwcpWebSocketServer)
                {

                    Routing.AddOrUpdateStaticRouting(
                        DestinationId:    networkingNodeId,
                        WebSocketServer:  wwcpWebSocketServer,
                        Priority:         0,
                        Timestamp:        timestamp
                    );

                    #region Send OnNewWebSocketServerConnection

                    //var logger = OnNewWebSocketServerConnection;
                    //if (logger is not null)
                    //{
                    //    try
                    //    {

                    //        await Task.WhenAll(logger.GetInvocationList().
                    //                               OfType <OnNetworkingNodeNewWebSocketConnectionDelegate>().
                    //                               Select (loggingDelegate => loggingDelegate.Invoke(
                    //                                                              timestamp,
                    //                                                              wwcpWebSocketServer,
                    //                                                              newConnection,
                    //                                                              networkingNodeId,
                    //                                                              sharedSubprotocols,
                    //                                                              eventTrackingId,
                    //                                                              cancellationToken
                    //                                                          )).
                    //                               ToArray());

                    //    }
                    //    catch (Exception e)
                    //    {
                    //        await HandleErrors(
                    //                  nameof(AWWCPNetworkingNode),
                    //                  nameof(OnNewWebSocketServerConnection),
                    //                  e
                    //              );
                    //    }
                    //}

                    #endregion

                }

            };

            #endregion

            #region OnWebSocketServerCloseMessageReceived

            //WebSocketServer.OnNetworkingNodeCloseMessageReceived += async (timestamp,
            //                                                               server,
            //                                                               connection,
            //                                                               networkingNodeId,
            //                                                               eventTrackingId,
            //                                                               statusCode,
            //                                                               reason,
            //                                                               cancellationToken) => {

            //    var logger = OnWebSocketServerCloseMessageReceived;
            //    if (logger is not null)
            //    {
            //        try
            //        {

            //            await Task.WhenAll(logger.GetInvocationList().
            //                                   OfType <OnNetworkingNodeCloseMessageReceivedDelegate>().
            //                                   Select (loggingDelegate => loggingDelegate.Invoke(
            //                                                                  timestamp,
            //                                                                  server,
            //                                                                  connection,
            //                                                                  networkingNodeId,
            //                                                                  eventTrackingId,
            //                                                                  statusCode,
            //                                                                  reason,
            //                                                                  cancellationToken
            //                                                              )).
            //                                   ToArray());

            //        }
            //        catch (Exception e)
            //        {
            //            await HandleErrors(
            //                      nameof(AWWCPNetworkingNode),
            //                      nameof(OnWebSocketServerCloseMessageReceived),
            //                      e
            //                  );
            //        }
            //    }

            //};

            #endregion

            #region OnWebSocketServerTCPConnectionClosed

            //WebSocketServer.OnNetworkingNodeTCPConnectionClosed += async (timestamp,
            //                                                              server,
            //                                                              connection,
            //                                                              networkingNodeId,
            //                                                              eventTrackingId,
            //                                                              reason,
            //                                                              cancellationToken) => {

            //    var logger = OnWebSocketServerTCPConnectionClosed;
            //    if (logger is not null)
            //    {
            //        try
            //        {

            //            await Task.WhenAll(logger.GetInvocationList().
            //                                   OfType <OnNetworkingNodeTCPConnectionClosedDelegate>().
            //                                   Select (loggingDelegate => loggingDelegate.Invoke(
            //                                                                  timestamp,
            //                                                                  server,
            //                                                                  connection,
            //                                                                  networkingNodeId,
            //                                                                  eventTrackingId,
            //                                                                  reason,
            //                                                                  cancellationToken
            //                                                              )).
            //                                   ToArray());

            //        }
            //        catch (Exception e)
            //        {
            //            await HandleErrors(
            //                      nameof(AWWCPNetworkingNode),
            //                      nameof(OnWebSocketServerTCPConnectionClosed),
            //                      e
            //                  );
            //        }
            //    }

            //};

            #endregion

            #region OnWebSocketServerStopped

            WebSocketServer.OnServerStopped += (timestamp,
                                                server,
                                                eventTrackingId,
                                                reason,
                                                cancellationToken) =>

                LogEvent(
                    OnWebSocketServerStopped,
                    loggingDelegate => loggingDelegate.Invoke(
                         timestamp,
                         server,
                         eventTrackingId,
                         reason,
                         cancellationToken
                    )
                );

            #endregion


            // (Generic) Error Handling

        }

        #endregion


        #region AddControlWebSocketServer(WebSocketServer)

        public void AddControlWebSocketServer(WebSocketServer WebSocketServer)
        {

            this.ControlWebSocketServer = WebSocketServer;

        }

        #endregion



        #region Shutdown(EventTrackingId = null, Message = true)

        /// <summary>
        /// Stop the heartbeat and maintenance timers, all attached WebSocket servers
        /// and close all WebSocket client connections (which also stops their
        /// automatic reconnects).
        /// </summary>
        /// <param name="EventTrackingId">An optional event tracking identification for correlating this request with other events.</param>
        /// <param name="Message">An optional message to include in the TCP server stopped event.</param>
        public async Task Stop(EventTracking_Id?  EventTrackingId   = null,
                               String?            Message           = null)
        {

            // Otherwise every node ever created keeps its timers ticking, and every
            // maintenance tick blocks a thread pool thread => thread pool starvation!
            await SendHeartbeatsTimer.DisposeAsync();
            await MaintenanceTimer.   DisposeAsync();

            await Task.WhenAll(
                      [.. wwcpWebSocketServers.Select(ocppWebSocketServer => ocppWebSocketServer.Stop(EventTrackingId, Message))]
                  );

            await Task.WhenAll(
                      [.. wwcpWebSocketClients.
                              OfType<org.GraphDefined.Vanaheimr.Hermod.WebSocket.WebSocketClient>().
                              Select(webSocketClient => webSocketClient.Close(
                                                            org.GraphDefined.Vanaheimr.Hermod.WebSocket.WebSocketFrame.ClosingStatusCode.NormalClosure,
                                                            Message,
                                                            EventTrackingId
                                                        ))]
                  );

            await Task.WhenAll(
                      [.. WWCPSshServers.Select(sshServer => sshServer.Stop (Message)),
                       .. WWCPSshClients.Select(sshClient => sshClient.Close(org.GraphDefined.Vanaheimr.Hermod.Messaging.MessageCloseCode.NormalClosure, Message))]
                  );

        }

        #endregion


        #region NextRequestId

        /// <summary>
        /// A request id of its own for the next request of this node: the one
        /// the counter was incremented to by this call, not whatever it says by
        /// the time it is read again - two requests made at once would get the
        /// same.
        /// </summary>
        public Request_Id NextRequestId

            => Request_Id.Parse(Interlocked.Increment(ref internalRequestId).ToString());

        #endregion


        public Byte[] GetEncryptionKey(NetworkingNode_Id  DestinationId,
                                       UInt16?            KeyId   = null)
        {
            return "5a733d6660df00c447ff184ae971e1d5bba5de5784768795ee6535867130aa12".FromHEX();
        }

        public Byte[] GetDecryptionKey(NetworkingNode_Id  SourceNodeId,
                                       UInt16?            KeyId   = null)
        {
            return "5a733d6660df00c447ff184ae971e1d5bba5de5784768795ee6535867130aa12".FromHEX();
        }


        /// <summary>
        /// A nonce for one encrypted message to the given networking node.
        /// </summary>
        /// <remarks>
        /// SecureDataTransfer encrypts with AES in counter mode, and its IV is this
        /// nonce followed by the counter. A nonce that came round again under the
        /// same key would give two messages the same key stream, and the XOR of
        /// their ciphertexts would be the XOR of their plaintexts. Every message
        /// therefore gets a random nonce of its own: under one key, two of them
        /// are unlikely to meet before some four billion messages.
        /// </remarks>
        /// <param name="DestinationId">The networking node the message is for.</param>
        /// <param name="KeyId">The key the message is encrypted with.</param>
        public UInt64 GetEncryptionNonce(NetworkingNode_Id  DestinationId,
                                         UInt16?            KeyId   = null)

            => BitConverter.ToUInt64(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8));

        /// <summary>
        /// The counter the key stream of one encrypted message starts from.
        /// </summary>
        /// <remarks>
        /// It may stay the same for every message, because the nonce in front of it
        /// is new for each one (GetEncryptionNonce).
        /// </remarks>
        /// <param name="DestinationId">The networking node the message is for.</param>
        /// <param name="KeyId">The key the message is encrypted with.</param>
        public UInt64 GetEncryptionCounter(NetworkingNode_Id  DestinationId,
                                           UInt16?            KeyId   = null)
        {
            return 1;
        }



        #region (private) GetValidUserRolesFor(Signatures)

        /// <summary>
        /// Return the valid user roles for the given request.
        /// </summary>
        /// <param name="Request"></param>
        private IEnumerable<UserRole> GetValidUserRolesFor(IEnumerable<Signature> Signatures)
        {

            var userRoles = new List<UserRole>();

            foreach (var signature in Signatures)
            {
                if (signature.Status == VerificationStatus.ValidSignature)
                {
                    foreach (var userRole in UserRoles)
                    {
                        if (userRole.KeyPairs.Any(keyPair => signature.KeyId.SequenceEqual(keyPair.PublicKeyBytes)))
                        {
                            userRoles.Add(userRole);
                        }
                    }
                }
            }

            return userRoles;

        }

        #endregion

        #region GetValidUserRolesFor(SignedRequest)

        /// <summary>
        /// Return the valid user roles for the given request.
        /// </summary>
        /// <param name="SignedRequest">A signed request.</param>
        public IEnumerable<UserRole> GetValidUserRolesFor(IRequest SignedRequest)
            => GetValidUserRolesFor(SignedRequest.Signatures);

        #endregion

        #region GetValidUserRolesFor(SignedResponse)

        /// <summary>
        /// Return the valid user roles for the given response.
        /// </summary>
        /// <param name="SignedResponse">A signed response.</param>
        public IEnumerable<UserRole> GetValidUserRolesFor(IResponse SignedResponse)
            => GetValidUserRolesFor(SignedResponse.Signatures);

        #endregion

        #region GetValidUserRolesFor(SignedMessage)

        /// <summary>
        /// Return the valid user roles for the given message.
        /// </summary>
        /// <param name="SignedMessage">A signed message.</param>
        public IEnumerable<UserRole> GetValidUserRolesFor(IMessage SignedMessage)
            => GetValidUserRolesFor(SignedMessage.Signatures);

        #endregion


        #region (Timer) DoSendHeartbeatsSync(State)

        /// <summary>
        /// A tick of the heartbeat timer: it starts sending the heartbeats and
        /// does not wait for them. A tick that comes while the heartbeats of
        /// the tick before are still being sent is left out.
        /// </summary>
        /// <remarks>
        /// A kind of node used to send them here itself, waiting for the answer
        /// with .Wait() on a thread of the thread pool: a back end slow to
        /// answer held one thread per node for as long as it took.
        /// </remarks>
        private void DoSendHeartbeatsSync(Object? State)
        {

            if (DisableSendHeartbeats || Interlocked.Exchange(ref sendingHeartbeats, 1) == 1)
                return;

            _ = SendHeartbeats(State);

        }

        private async Task SendHeartbeats(Object? State)
        {
            try
            {
                await DoSendHeartbeatsAsync(State);
            }
            catch (Exception e)
            {
                DebugX.LogException(e, nameof(DoSendHeartbeatsAsync));
            }
            finally
            {
                Volatile.Write(ref sendingHeartbeats, 0);
            }
        }

        /// <summary>
        /// Send this node's heartbeats: none, unless a kind of node overrides
        /// this. Not asked where they are switched off, and not asked again
        /// before the heartbeats it is sending are sent.
        /// </summary>
        protected virtual Task DoSendHeartbeatsAsync(Object? State)
            => Task.CompletedTask;

        #endregion

        #region (Timer) DoMaintenance(State)

        /// <summary>
        /// A tick of the maintenance timer: it starts this node's maintenance
        /// and does not wait for it. A tick that comes while the maintenance of
        /// the tick before is still at work is left out.
        /// </summary>
        /// <remarks>
        /// It used to wait for the maintenance, with .Wait() on a thread of the
        /// thread pool, and the maintenance waited for up to five seconds for a
        /// lock that every node of the process shared. With many nodes ticking
        /// every second the waits took every thread there was: a charging
        /// station's tests, which make a station with two nodes for nearly
        /// every test, hung on a machine with four cores. Now each node waits
        /// for nobody else, and nothing waits for it.
        /// </remarks>
        private void DoMaintenanceSync(Object? State)
        {

            if (DisableMaintenanceTasks || Interlocked.Exchange(ref maintaining, 1) == 1)
                return;

            _ = DoMaintenance(State);

        }

        private async Task DoMaintenance(Object? State)
        {
            try
            {

                await DoMaintenanceAsync(State);

            }
            catch (Exception e)
            {

                while (e.InnerException is not null)
                    e = e.InnerException;

                DebugX.LogException(e);

            }
            finally
            {
                Volatile.Write(ref maintaining, 0);
            }
        }

        protected virtual async Task DoMaintenanceAsync(Object? State)
        {

            //DebugX.Log($"Node {Id}: DoMaintenanceAsync(State)");

            await Task.Delay(1);

            if (Timestamp.Now > lastRoutesBroadcast + TimeSpan.FromSeconds(10))
            {

                //lastRoutesBroadcast = Timestamp.Now;

                //var routes = OCPP.Routing.GetNetworkRoutingInformation();
                //if (routes.Any())
                //{

                //    var notifyNetworkTopologyMessage = new NotifyNetworkTopologyMessage(
                //                                           Destination:                  SourceRouting.Broadcast,
                //                                           NetworkTopologyInformation:   new NetworkTopologyInformation(
                //                                                                             RoutingNode:  Id,
                //                                                                             Routes:       routes,
                //                                                                             NotBefore:    null,
                //                                                                             NotAfter:     null,
                //                                                                             Priority:     null
                //                                                                         )
                //                                       );

                //    var rr = OCPP.OUT.NotifyNetworkTopology(notifyNetworkTopologyMessage);

                //}

            }

            //foreach (var enqueuedRequest in EnqueuedRequests.ToArray())
            //{
            //    //if (CSClient is ChargingStationWSClient wsClient)
            //    //{

            //    //    var response = await wsClient.SendRequest(
            //    //                             enqueuedRequest.DestinationId,
            //    //                             enqueuedRequest.Command,
            //    //                             enqueuedRequest.Request.RequestId,
            //    //                             enqueuedRequest.RequestJSON
            //    //                         );

            //    //    enqueuedRequest.ResponseAction(response);

            //    //    EnqueuedRequests.Remove(enqueuedRequest);

            //    //}
            //}

        }

        #endregion



        #region (private) LogEvent(Logger, LogHandler, ...)

        private Task LogEvent<TDelegate>(TDelegate?                                         Logger,
                                         Func<TDelegate, Task>                              LogHandler,
                                         [CallerArgumentExpression(nameof(Logger))] String  EventName     = "",
                                         [CallerMemberName()]                       String  OCPPCommand   = "")

            where TDelegate : Delegate

                => LogEvent(
                       nameof(AWWCPNetworkingNode),
                       Logger,
                       LogHandler,
                       EventName,
                       OCPPCommand
                   );

        #endregion

        #region LogEvent(OCPPIO, Logger, LogHandler, ...)

        public async Task LogEvent<TDelegate>(String                                             OCPPIO,
                                              TDelegate?                                         Logger,
                                              Func<TDelegate, Task>                              LogHandler,
                                              [CallerArgumentExpression(nameof(Logger))] String  EventName     = "",
                                              [CallerMemberName()]                       String  OCPPCommand   = "")

            where TDelegate : Delegate

        {
            if (Logger is not null)
            {
                try
                {

                    await Task.WhenAll(
                              Logger.GetInvocationList().
                                     OfType<TDelegate>().
                                     Select(LogHandler)
                          );

                }
                catch (Exception e)
                {
                    await HandleErrors(OCPPIO, $"{OCPPCommand}.{EventName}", e);
                }
            }
        }

        #endregion

        #region (virtual) HandleErrors(Module, Caller, ErrorResponse)

        public virtual Task HandleErrors(String  Module,
                                         String  Caller,
                                         String  ErrorResponse)
        {

            DebugX.Log($"{Module}.{Caller}: {ErrorResponse}");

            return Task.CompletedTask;

        }

        #endregion

        #region (virtual) HandleErrors(Module, Caller, ExceptionOccurred)

        public virtual Task HandleErrors(String     Module,
                                         String     Caller,
                                         Exception  ExceptionOccurred)
        {

            DebugX.LogException(ExceptionOccurred, $"{Module}.{Caller}");

            return Task.CompletedTask;

        }

        #endregion


    }

}
