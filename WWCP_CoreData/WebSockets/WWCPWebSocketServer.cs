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

using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using org.GraphDefined.Vanaheimr.Illias;
using org.GraphDefined.Vanaheimr.Hermod;
using org.GraphDefined.Vanaheimr.Hermod.DNS;
using org.GraphDefined.Vanaheimr.Hermod.HTTP;
using org.GraphDefined.Vanaheimr.Hermod.Sockets;
using org.GraphDefined.Vanaheimr.Hermod.Messaging;
using org.GraphDefined.Vanaheimr.Hermod.WebSocket;

using cloud.charging.open.protocols.WWCP;
using cloud.charging.open.protocols.WWCP.NetworkingNode;
using org.GraphDefined.Vanaheimr.Hermod.TCP;
using Microsoft.Extensions.Logging;
using org.GraphDefined.Vanaheimr.MetrologicalCBOR;
using org.GraphDefined.Vanaheimr.TOTP;

#endregion

namespace cloud.charging.open.protocols.WWCP.WebSockets
{

    public class NetworkingNodeConnections(NetworkingNode_Id                DestinationNodeId,
                                           List<WebSocketServerConnection>  ConnectionInfos)
    {

        public NetworkingNode_Id                DestinationNodeId             { get; } = DestinationNodeId;
        public List<WebSocketServerConnection>  WebSocketServerConnections    { get; } = ConnectionInfos;

    }


    /// <summary>
    /// The WWCP HTTP WebSocket server.
    /// </summary>
    /// <remarks>
    /// What a second connection of an identity that is still connected gets is Hermod's WebSocket
    /// server's to decide, by its DuplicatePolicy (white paper "EVQI Transport", chapter 12). By
    /// default it probes the older connection with a ping: one that answers stays, and the newer is
    /// refused with 409 and a Retry-After; one that does not is closed as unresponsive (4001), and the
    /// newer is served. The identity is the pair of who signed in and the networking node it connects
    /// as (<see cref="DuplicateIdentityOf"/>), as over SSH: neither alone. The login alone would refuse
    /// the second station a local controller connects under its one login; the networking node alone
    /// would refuse a station's direct connection while a local controller is connected for it.
    /// </remarks>
    public partial class WWCPWebSocketServer : WebSocketServer,
                                               IWWCPWebSocketServer
    {

        #region Data

        /// <summary>
        /// The default HTTP server name.
        /// </summary>
        public const       String                                                              DefaultHTTPServiceName    = "GraphDefined WWCP WebSocket Server";

        public const       String                                                              LogfileName               = "CSMSWSServer.log";

        protected readonly ConcurrentDictionary<NetworkingNode_Id, NetworkingNodeConnections>  connectedNetworkingNodes  = [];

        /// <summary>
        /// The names a connected networking node is reached by besides the one it came under, each
        /// with that one: see <see cref="ReachAs"/>.
        /// </summary>
        private   readonly ConcurrentDictionary<NetworkingNode_Id, NetworkingNode_Id>          reachedAs                 = [];

        private   readonly ConcurrentDictionary<NetworkingNode_Id, ImmutableHashSet<NetworkingNode_Id>>  mayActFor  = [];

        /// <summary>
        /// The networking nodes that are let in with their client certificate
        /// only, see RequireACertificateOf.
        /// </summary>
        private   readonly ConcurrentDictionary<NetworkingNode_Id, Byte>  certificateOnly  = [];

        /// <summary>
        /// How often each identity had a second connection, by what it got: see DuplicateConnectionsOf.
        /// </summary>
        private   readonly ConcurrentDictionary<(String Identity, WebSocketDuplicateDecision Decision), UInt64>  duplicateConnections  = [];

        #endregion

        #region Properties

        /// <summary>
        /// The parent networking node.
        /// </summary>
        public INetworkingNode                 NetworkingNode    { get; }

        /// <summary>
        /// The enumeration of all connected networking nodes.
        /// </summary>
        public IEnumerable<NetworkingNodeConnections>  ConnectedNetworkingNodes
            => connectedNetworkingNodes.Values;

        /// <summary>
        /// The enumeration of all connected networking node identifications.
        /// </summary>
        public IEnumerable<NetworkingNode_Id>  ConnectedNetworkingNodeIds
            => connectedNetworkingNodes.Keys;

        /// <summary>
        /// The request timeout for messages sent by this HTTP WebSocket server.
        /// </summary>
        public TimeSpan?                       RequestTimeout    { get; set; }

        /// <summary>
        /// The JSON formatting to use.
        /// </summary>
        public Formatting                      JSONFormatting    { get; set; }
            = Formatting.None;

        /// <summary>
        /// Whether the binary frames of a connection that agreed on the given subprotocol are
        /// CBOR: told of by OnCBORMessageReceived and OnCBORMessageSent as well, decoded - as
        /// a text frame is told of by OnJSONMessageReceived after OnTextMessageReceived. None
        /// by default - which subprotocols those are is for the protocol that names them to say.
        /// </summary>
        public Func<String?, Boolean>          SubprotocolIsCBOR    { get; set; }
            = subprotocol => false;

        /// <summary>
        /// Messages go over HTTP WebSockets.
        /// </summary>
        public MessageTransport                Transport
            => MessageTransport.WebSocket;

        /// <summary>
        /// Where the server listens.
        /// </summary>
        public String                          TransportDescription
            => IPSocket.ToString();

        /// <summary>
        /// Whether the given client certificate was let through the TLS
        /// handshake by the key pin of its key rather than by a chain - and so
        /// names no networking node: the networking node of its connection is
        /// the one of its path, and the application that pinned the key says
        /// whether the key may connect as it. Null, the default, for a server
        /// that pins no keys: every client certificate names the networking node
        /// of its common name, as before.
        /// </summary>
        /// <remarks>
        /// A key pin vouches for a key and for nothing that is written around
        /// it. Anybody can wrap a pinned key into a certificate of their own
        /// making with any common name at all, so a common name read from such
        /// a certificate would let the key of one charging station connect as
        /// another - and would turn its own station away with a 403 for a path
        /// that is its own. A certificate accepted by its key pin contributes
        /// its key pin and nothing else (EVQI Transport, key pins, 5.4).
        ///
        /// Asked whenever the identity of a connection is worked out: before
        /// the 101, when it is registered, and when it is authenticated.
        /// </remarks>
        public Func<X509Certificate2, Boolean>? AcceptedByKeyPin    { get; set; }

        /// <summary>
        /// How many sign-ins with credentials that were wrong one address is given within a minute
        /// before it is told to wait (429 Too Many Requests) rather than asked again - or null,
        /// where they are not counted. Null by default.
        /// </summary>
        /// <remarks>
        /// For a server whose passwords are worth guessing at from wherever it can be reached: one a
        /// charging station serves. A request without credentials is not counted - it is how a client
        /// asks what to come with - and neither is a client certificate, which nobody guesses.
        /// Counted by address, since a wrong guess names whichever login it likes.
        /// </remarks>
        public UInt32?                          MaxFailedSignInsPerMinute    { get; set; }

        private readonly ConcurrentDictionary<String, Queue<DateTimeOffset>>  failedSignIns  = new (StringComparer.Ordinal);

        #endregion

        #region Events

        #region Common Connection Management

        /// <summary>
        /// An event sent whenever the connection of a networking node has been
        /// accepted and registered, before it is answered with 101 Switching
        /// Protocols - so that the networking node can be routed to by the time
        /// it knows it is connected.
        /// </summary>
        /// <remarks>
        /// Nothing can be sent on the connection yet: a frame sent now waits for
        /// the 101, which is only sent once every handler has returned.
        /// OnNetworkingNodeNewWebSocketConnection follows once it has been.
        /// </remarks>
        public event OnNetworkingNodeNewWebSocketConnectionDelegate?  OnNetworkingNodeWebSocketConnectionAccepted;

        /// <summary>
        /// An event sent whenever the HTTP connection switched successfully to web socket.
        /// </summary>
        public event OnNetworkingNodeNewWebSocketConnectionDelegate?  OnNetworkingNodeNewWebSocketConnection;

        /// <summary>
        /// An event sent whenever a web socket close frame was received.
        /// </summary>
        public event OnNetworkingNodeCloseMessageReceivedDelegate?    OnNetworkingNodeCloseMessageReceived;

        /// <summary>
        /// An event sent whenever a TCP connection was closed.
        /// </summary>
        public event OnNetworkingNodeTCPConnectionClosedDelegate?     OnNetworkingNodeTCPConnectionClosed;

        #endregion

        #region JSON/CBOR Message Sent/Received

        /// <summary>
        /// An event sent whenever a JSON message was sent.
        /// </summary>
        public event     OnWebSocketServerJSONMessageSentDelegate?         OnJSONMessageSent;

        /// <summary>
        /// An event sent whenever a JSON message was received.
        /// </summary>
        public event     OnWebSocketServerJSONMessageReceivedDelegate?     OnJSONMessageReceived;

        /// <summary>
        /// An event sent whenever a JSON message was received.
        /// </summary>
        public event     OnWebSocketServerJSONMessageReceivedDelegate?     OnJSONMessageReceived2;


        /// <summary>
        /// An event sent whenever a CBOR message was sent: a binary frame over a connection
        /// whose subprotocol is CBOR, see SubprotocolIsCBOR - after OnBinaryMessageSent.
        /// </summary>
        public event     OnWebSocketServerCBORMessageSentDelegate?         OnCBORMessageSent;

        /// <summary>
        /// An event sent whenever a CBOR message was received: a binary frame over a connection
        /// whose subprotocol is CBOR, see SubprotocolIsCBOR - after OnBinaryMessageReceived.
        /// </summary>
        public event     OnWebSocketServerCBORMessageReceivedDelegate?     OnCBORMessageReceived;

        /// <summary>
        /// An event sent whenever a CBOR message was received, for further processing.
        /// </summary>
        public event     OnWebSocketServerCBORMessageReceivedDelegate?     OnCBORMessageReceived2;

        #endregion

        #endregion

        #region Constructor(s)

        /// <summary>
        /// Create a new WWCP HTTP WebSocket server.
        /// </summary>
        /// <param name="HTTPServiceName">An optional identification string for the HTTP service.</param>
        /// <param name="IPAddress">An IP address to listen on.</param>
        /// <param name="TCPPort">An optional TCP port for the HTTP server.</param>
        /// <param name="Description">An optional description of this HTTP WebSocket service.</param>
        /// 
        /// <param name="RequireAuthentication">Require a HTTP Basic Authentication of all charging boxes.</param>
        /// 
        /// <param name="DNSClient">An optional DNS client to use.</param>
        /// <param name="AutoStart">Start the server immediately.</param>
        public WWCPWebSocketServer(INetworkingNode                                           NetworkingNode,

                                   IPAddress?                                               IPAddress                    = null,
                                   IPPort?                                                   HTTPPort                     = null,
                                   String?                                                   HTTPServerName               = null,
                                   I18NString?                                               Description                  = null,

                                   Boolean?                                                  RequireAuthentication        = true,
                                   IEnumerable<String>?                                      SecWebSocketProtocols        = null,
                                   SubprotocolSelectorDelegate?                              SubprotocolSelector          = null,
                                   Boolean                                                   DisableWebSocketPings        = false,
                                   TimeSpan?                                                 WebSocketPingEvery           = null,
                                   TimeSpan?                                                 SlowNetworkSimulationDelay   = null,

                                   UInt32?                                                   BufferSize                   = null,
                                   TimeSpan?                                                 ReceiveTimeout               = null,
                                   TimeSpan?                                                 SendTimeout                  = null,
                                   TCPEchoLoggingDelegate?                                   LoggingHandler               = null,

                                   ServerCertificateSelectorDelegate?                        ServerCertificateSelector    = null,
                                   RemoteTLSClientCertificateValidationHandler<ITCPServer>?  ClientCertificateValidator   = null,
                                   LocalCertificateSelectionHandler?                         LocalCertificateSelector     = null,
                                   SslProtocols?                                             AllowedTLSProtocols          = null,
                                   Boolean?                                                  ClientCertificateRequired    = null,
                                   Boolean?                                                  CheckCertificateRevocation   = null,

                                   ConnectionIdBuilder?                                      ConnectionIdBuilder          = null,
                                   UInt32?                                                   MaxClientConnections         = null,
                                   IDNSClient?                                               DNSClient                    = null,

                                   Boolean?                                                  DisableMaintenanceTasks      = false,
                                   TimeSpan?                                                 MaintenanceInitialDelay      = null,
                                   TimeSpan?                                                 MaintenanceEvery             = null,

                                   Boolean?                                                  DisableWardenTasks           = false,
                                   TimeSpan?                                                 WardenInitialDelay           = null,
                                   TimeSpan?                                                 WardenCheckEvery             = null,

                                   ILoggerFactory?                                           LoggerFactory                = null,
                                   Boolean?                                                  AutoStart                    = false)

            : base(IPAddress,
                   HTTPPort,
                   HTTPServerName,
                   Description,

                   RequireAuthentication,
                   SecWebSocketProtocols,
                   SubprotocolSelector,
                   DisableWebSocketPings,
                   WebSocketPingEvery,
                   SlowNetworkSimulationDelay,

                   BufferSize,
                   ReceiveTimeout,
                   SendTimeout,
                   LoggingHandler,

                   ServerCertificateSelector,
                   ClientCertificateValidator,
                   LocalCertificateSelector,
                   AllowedTLSProtocols,
                   ClientCertificateRequired,
                   CheckCertificateRevocation,

                   ConnectionIdBuilder,
                   MaxClientConnections,
                   DNSClient,

                   DisableMaintenanceTasks,
                   MaintenanceInitialDelay,
                   MaintenanceEvery,

                   DisableWardenTasks,
                   WardenInitialDelay,
                   WardenCheckEvery,

                   LoggerFactory,
                   AutoStart: false)

        {

            this.NetworkingNode                  = NetworkingNode;

            //this.Logger                          = new ChargePointwebsocketClient.CPClientLogger(this,
            //                                                                                LoggingPath,
            //                                                                                LoggingContext,
            //                                                                                LogfileCreator);

            // WebSockets over HTTP/2 as well (RFC 8441), on the same port: a
            // client that asks for "h2" - or, without TLS, starts with the
            // connection preface of HTTP/2 - opens its WebSocket by an extended
            // CONNECT, and is validated and authenticated as every other. A
            // client of HTTP/1.1 notices nothing. Switched off by AcceptHTTP2.
            base.AcceptHTTP2                     = true;

            // And over HTTP/3 (RFC 9220), on the UDP port of the number of the
            // TCP port, where the server has TLS and a certificate that can be
            // shown over QUIC - ECDSA P-256, ECDSA P-384 or RSA. Where it has
            // not, or the UDP port is taken, it runs as it would without, and
            // WhyNoHTTP3 says why. While it takes them it says so with every
            // WebSocket it accepts (Alt-Svc), which is what a client that
            // leaves the version of HTTP to its server goes by. Switched off
            // by AcceptHTTP3.
            base.AcceptHTTP3                     = true;

            // A one-time password in the "TOTP" request header names no login:
            // here it is the one of the networking node the path names, which
            // is who a connection says it is before it has shown anything.
            base.TOTPLoginOfAConnection          = (connection, request) => NodeOfThePath(request)?.ToString();

            base.OnValidateTCPConnection        += ValidateTCPConnection;
            base.OnValidateWebSocketConnection  += ValidateWebSocketConnection;
            base.OnWebSocketConnectionAccepted  += RegisterNewWebSocketConnection;
            base.OnNewWebSocketConnection       += ProcessNewWebSocketConnection;
            base.OnCloseMessageReceived         += ProcessCloseMessage;
            base.OnTCPConnectionClosed          += ProcessTCPConnectionClosed;
            base.OnDuplicateConnection          += CountDuplicateConnection;

            // Text and binary messages are received via the
            // ProcessTextMessage/ProcessBinaryMessage overrides!

            base.OnPingMessageReceived          += (timestamp, server, connection, frame, eventTrackingId, pingMessage, ct) => {
                                                       DebugX.Log($"HTTP WebSocket Server '{connection.RemoteSocket}' Ping received:   '{frame.Payload.ToUTF8String()}'");
                                                       return Task.CompletedTask;
                                                   };

            base.OnPongMessageReceived          += (timestamp, server, connection, frame, eventTrackingId, pingMessage, ct) => {
                                                       DebugX.Log($"HTTP WebSocket Server '{connection.RemoteSocket}' Pong received:   '{frame.Payload.ToUTF8String()}'");
                                                       return Task.CompletedTask;
                                                   };

            base.OnCloseMessageReceived         += (timestamp, server, connection, frame, eventTrackingId, closingStatusCode, closingReason, ct) => {
                                                       DebugX.Log($"HTTP WebSocket Server '{connection.Login}' Close received:  '{closingStatusCode}', '{closingReason ?? ""}'");
                                                       return Task.CompletedTask;
                                                   };

            if (AutoStart ?? false)
                Start().GetAwaiter().GetResult();

        }

        #endregion


        // HTTP Basic Auth

        #region AddOrUpdateHTTPBasicAuth (NetworkingNodeId, Password)

        /// <summary>
        /// Add the given HTTP Basic Authentication password for the given networking node.
        /// </summary>
        /// <param name="NetworkingNodeId">The unique identification of the networking node.</param>
        /// <param name="Password">The password of the charging station.</param>
        public HTTPBasicAuthentication AddOrUpdateHTTPBasicAuth(NetworkingNode_Id  NetworkingNodeId,
                                                                String             Password)

            => AddOrUpdateHTTPBasicAuth(
                   NetworkingNodeId.ToString(),
                   Password
               );

        #endregion

        #region RemoveHTTPBasicAuth      (NetworkingNodeId)

        /// <summary>
        /// Remove the given HTTP Basic Authentication for the given networking node.
        /// </summary>
        /// <param name="NetworkingNodeId">The unique identification of the networking node.</param>
        public Boolean RemoveHTTPBasicAuth(NetworkingNode_Id NetworkingNodeId)

            => RemoveHTTPBasicAuth(
                   NetworkingNodeId.ToString()
               );

        #endregion


        // Networking nodes reached under other names

        #region ReachAs(Name, NetworkingNodeId) / NoLongerReachAs(Name)

        /// <summary>
        /// Reach the networking node that connects under the given identification under the given
        /// name as well: what is sent to that name goes over its connection, as what is sent to the
        /// node itself does.
        /// </summary>
        /// <remarks>
        /// A name for the same far end, and not a node behind it: a message for it goes over the
        /// connection in whichever networking mode that was connected in - where a message for a node
        /// behind another goes through that one only in the overlay network, see
        /// <see cref="WWCPConnectionExtensions.Carries"/>. So a node that speaks to its CSMS by that
        /// name reaches it over the connection the CSMS made, under whatever name it came.
        /// The routing of the networking node is the caller's to tell: this is where a message ends
        /// up once the routing has led it to this server.
        /// </remarks>
        /// <param name="Name">The name it is reached by as well.</param>
        /// <param name="NetworkingNodeId">The identification it connects under.</param>
        public void ReachAs(NetworkingNode_Id  Name,
                            NetworkingNode_Id  NetworkingNodeId)
        {
            reachedAs[Name] = NetworkingNodeId;
        }

        /// <summary>
        /// The identification of the networking node that is reached under the given name as well,
        /// or null where nothing is.
        /// </summary>
        /// <param name="Name">A name given with <see cref="ReachAs"/>.</param>
        public NetworkingNode_Id? ReachedAs(NetworkingNode_Id Name)

            => reachedAs.TryGetValue(Name, out var networkingNodeId)
                   ? networkingNodeId
                   : null;

        /// <summary>
        /// Reach nothing under the given name any more. Whether there was something.
        /// </summary>
        /// <param name="Name">A name given with <see cref="ReachAs"/>.</param>
        public Boolean NoLongerReachAs(NetworkingNode_Id Name)

            => reachedAs.TryRemove(Name, out _);

        #endregion


        // Networking nodes connecting as others

        #region AllowToActFor    (NetworkingNodeId, NetworkingNodeIds)

        /// <summary>
        /// Allow the given networking node - a local controller, say - to connect
        /// as each of the given ones, with credentials of its own: its client
        /// certificate, or its HTTP Basic or TOTP login (OCPP 2.1 Part 4, 6.2 and
        /// 6.5). A connection with the credentials of one networking node and the
        /// name of another in its path is refused otherwise.
        /// </summary>
        /// <param name="NetworkingNodeId">The networking node whose credentials open the connections.</param>
        /// <param name="NetworkingNodeIds">The networking nodes it may connect as.</param>
        public void AllowToActFor(NetworkingNode_Id               NetworkingNodeId,
                                  IEnumerable<NetworkingNode_Id>  NetworkingNodeIds)

            => mayActFor.AddOrUpdate(
                   NetworkingNodeId,
                   _       => ImmutableHashSet.CreateRange(NetworkingNodeIds),
                   (_, ids) => ids.Union(NetworkingNodeIds)
               );

        #endregion

        #region DisallowToActFor (NetworkingNodeId, NetworkingNodeIds)

        /// <summary>
        /// No longer allow the given networking node to connect as the given ones.
        /// A connection it has open as one of them stays open.
        /// </summary>
        /// <param name="NetworkingNodeId">The networking node whose credentials opened the connections.</param>
        /// <param name="NetworkingNodeIds">The networking nodes it may no longer connect as.</param>
        public void DisallowToActFor(NetworkingNode_Id               NetworkingNodeId,
                                     IEnumerable<NetworkingNode_Id>  NetworkingNodeIds)
        {

            var disallowed = NetworkingNodeIds.ToArray();

            while (mayActFor.TryGetValue(NetworkingNodeId, out var ids))
            {

                var rest = ids.Except(disallowed);

                if (rest.IsEmpty
                        ? mayActFor.TryRemove(KeyValuePair.Create(NetworkingNodeId, ids))
                        : mayActFor.TryUpdate(NetworkingNodeId, rest, ids))
                {
                    return;
                }

            }

        }

        #endregion

        #region MayActFor        (NetworkingNodeId, OtherNetworkingNodeId)

        /// <summary>
        /// Whether the given networking node may connect as the other one.
        /// </summary>
        /// <param name="NetworkingNodeId">The networking node whose credentials open the connection.</param>
        /// <param name="OtherNetworkingNodeId">The networking node it connects as.</param>
        public Boolean MayActFor(NetworkingNode_Id  NetworkingNodeId,
                                 NetworkingNode_Id  OtherNetworkingNodeId)

            => mayActFor.TryGetValue(NetworkingNodeId, out var ids) &&
               ids.Contains(OtherNetworkingNodeId);

        #endregion


        // Networking nodes that are to show their client certificate

        #region RequireACertificateOf        (NetworkingNodeId)

        /// <summary>
        /// Let the given networking node in with its client certificate only -
        /// security profile 3 - and no longer with an HTTP Basic or TOTP login
        /// of its own, however right.
        /// </summary>
        /// <remarks>
        /// One port may serve security profiles 2 and 3 side by side: with
        /// authentication required, a client certificate the TLS handshake took
        /// is authentication enough, and a password still is for a networking
        /// node not named here. Named here, its password opens nothing - which
        /// is what makes a password copied off a profile 3 station worthless.
        /// A certificate counts whichever networking node it names, so a local
        /// controller may still act for it with its own (AllowToActFor).
        /// </remarks>
        /// <param name="NetworkingNodeId">The networking node that is to show its client certificate.</param>
        public void RequireACertificateOf(NetworkingNode_Id NetworkingNodeId)

            => certificateOnly.TryAdd(NetworkingNodeId, 0);

        #endregion

        #region NoLongerRequireACertificateOf(NetworkingNodeId)

        /// <summary>
        /// Let the given networking node in with a password again. A connection
        /// it has open stays open.
        /// </summary>
        /// <param name="NetworkingNodeId">The networking node that may use a password again.</param>
        public void NoLongerRequireACertificateOf(NetworkingNode_Id NetworkingNodeId)

            => certificateOnly.TryRemove(NetworkingNodeId, out _);

        #endregion

        #region MustShowACertificate         (NetworkingNodeId)

        /// <summary>
        /// Whether the given networking node is let in with its client
        /// certificate only.
        /// </summary>
        /// <remarks>
        /// Virtual, for an application that knows it otherwise - by a group of
        /// logins, by the security profile it keeps per station.
        /// </remarks>
        /// <param name="NetworkingNodeId">The networking node a connection is for.</param>
        public virtual Boolean MustShowACertificate(NetworkingNode_Id NetworkingNodeId)

            => certificateOnly.ContainsKey(NetworkingNodeId);

        #endregion


        // Connection management...

        #region (protected) ValidateTCPConnection         (LogTimestamp, Server, Connection, EventTrackingId, CancellationToken)

        private Task<ConnectionFilterResponse> ValidateTCPConnection(DateTimeOffset                LogTimestamp,
                                                                     AWebSocketEndpoint            Server,
                                                                     System.Net.Sockets.TcpClient  Connection,
                                                                     EventTracking_Id              EventTrackingId,
                                                                     CancellationToken             CancellationToken)
        {

            return Task.FromResult(ConnectionFilterResponse.Accepted());

        }

        #endregion

        #region (protected) ValidateWebSocketConnection   (LogTimestamp, Server, Connection, HTTPRequest, EventTrackingId, CancellationToken)

        private Task<HTTPResponse?> ValidateWebSocketConnection(DateTimeOffset             LogTimestamp,
                                                                AWebSocketEndpoint         Server,
                                                                WebSocketServerConnection  Connection,
                                                                EventTracking_Id           EventTrackingId,
                                                                CancellationToken          CancellationToken)
        {

            #region Get HTTP request...

            // The HTTP request is attached to the connection before this event is fired,
            // but stay defensive: Without a HTTP request we can not authenticate anyone!
            if (Connection.HTTPRequest is not HTTPRequest httpRequest)
                return Task.FromResult<HTTPResponse?>(
                           new HTTPResponse.Builder(
                               Timestamp.Now,
                               EventTrackingId,
                               TimeSpan.Zero,
                               new HTTPSource(Connection.RemoteSocket),
                               Connection.LocalSocket,
                               Connection.RemoteSocket,
                               ConnectionType.Close,
                               HTTPStatusCode.BadRequest,
                               CancellationToken: CancellationToken
                           ).AsImmutable
                       );

            #endregion

            #region Verify 'Sec-WebSocket-Protocol'...

            if (Connection.HTTPRequest?.SecWebSocketProtocol is null ||
                Connection.HTTPRequest?.SecWebSocketProtocol.Any() == false)
            {

                DebugX.Log($"{nameof(WWCPWebSocketServer)} connection from {Connection.RemoteSocket}: Missing 'Sec-WebSocket-Protocol' HTTP header!");

                return Task.FromResult<HTTPResponse?>(
                           new HTTPResponse.Builder(httpRequest) {
                               HTTPStatusCode  = HTTPStatusCode.BadRequest,
                               Server          = HTTPServiceName,
                               Date            = Timestamp.Now,
                               ContentType     = HTTPContentType.Application.JSON_UTF8,
                               Content         = JSONObject.Create(
                                                     new JProperty("description",
                                                     JSONObject.Create(
                                                         new JProperty("en", "Missing 'Sec-WebSocket-Protocol' HTTP header!")
                                                     ))).ToUTF8Bytes(),
                               Connection      = ConnectionType.Close
                           }.AsImmutable);

            }
            else if (!new HashSet<String>(SecWebSocketProtocols).Overlaps(Connection.HTTPRequest?.SecWebSocketProtocol ?? []))
            {

                var error = $"This WebSocket service only supports {SecWebSocketProtocols.Select(id => $"'{id}'").AggregateWith(", ")}!";

                DebugX.Log($"{nameof(WWCPWebSocketServer)} connection from {Connection.RemoteSocket}: {error}");

                return Task.FromResult<HTTPResponse?>(
                           new HTTPResponse.Builder(httpRequest) {
                               HTTPStatusCode  = HTTPStatusCode.BadRequest,
                               Server          = HTTPServiceName,
                               Date            = Timestamp.Now,
                               ContentType     = HTTPContentType.Application.JSON_UTF8,
                               Content         = JSONObject.Create(
                                                     new JProperty("description",
                                                         JSONObject.Create(
                                                             new JProperty("en", error)
                                                     ))).ToUTF8Bytes(),
                               Connection      = ConnectionType.Close
                           }.AsImmutable);

            }

            #endregion

            #region Verify the networking node against its credentials

            // The networking node of a connection is the last segment of its path
            // (OCPP 2.1 Part 4, 3.1.1), and credentials of another networking node
            // do not make it that one: a station's password, its one-time password
            // or its certificate opens no connection as another station - unless
            // the networking node of the credentials may connect as the one of the
            // path, see AllowToActFor.
            //
            // Refused here, before the 101, where this server knows the credentials
            // to be right. Where it does not, whoever checks them decides, as for
            // any credentials: wrong ones are refused as wrong, and right ones, which
            // only somebody else could check, open a connection that is not
            // registered and so closed once its 101 has gone out, see
            // RegisterNewWebSocketConnection. Refused here as well, they would say to
            // anybody who asks, with wrong credentials, which networking node may
            // connect as which.
            var (fromPath, fromCredentials) = IdentitiesOf(Connection, httpRequest);

            if (fromPath.       HasValue &&
                fromCredentials.HasValue &&
                fromPath.Value != fromCredentials.Value &&
               !MayActFor(fromCredentials.Value, fromPath.Value) &&
                KnowsTheCredentialsOf(Connection, httpRequest))
            {

                var error = $"'{fromCredentials.Value}' may not connect as '{fromPath.Value}'!";

                DebugX.Log($"{nameof(WWCPWebSocketServer)} connection from {Connection.RemoteSocket}: {error}");

                return Task.FromResult<HTTPResponse?>(
                           new HTTPResponse.Builder(httpRequest) {
                               HTTPStatusCode  = HTTPStatusCode.Forbidden,
                               Server          = HTTPServiceName,
                               Date            = Timestamp.Now,
                               ContentType     = HTTPContentType.Application.JSON_UTF8,
                               Content         = JSONObject.Create(
                                                     new JProperty("description",
                                                         JSONObject.Create(
                                                             new JProperty("en", error)
                                                     ))).ToUTF8Bytes(),
                               Connection      = ConnectionType.Close
                           }.AsImmutable);

            }

            #endregion

            #region Verify that a networking node to show its certificate shows it

            // Whether or not this server requires authentication: a password,
            // however right, opens nothing for a networking node that is let in
            // with its client certificate only (security profile 3), see
            // RequireACertificateOf.
            var networkingNodeId = fromPath ?? fromCredentials;

            // A certificate let in by its key pin is shown as well, although it
            // names nobody: whose key it is, is the pinning application's to say.
            if (networkingNodeId.HasValue &&
                MustShowACertificate(networkingNodeId.Value) &&
                CertificateIdentityOf(Connection, httpRequest) is null &&
                !IsKeyPinned(ClientCertificateOf(Connection, httpRequest)))
            {

                var error = $"'{networkingNodeId.Value}' is let in with its client certificate only!";

                DebugX.Log($"{nameof(WWCPWebSocketServer)} connection from {Connection.RemoteSocket}: {error}");

                return Task.FromResult<HTTPResponse?>(
                           new HTTPResponse.Builder(httpRequest) {
                               HTTPStatusCode  = HTTPStatusCode.Unauthorized,
                               Server          = HTTPServiceName,
                               Date            = Timestamp.Now,
                               ContentType     = HTTPContentType.Application.JSON_UTF8,
                               Content         = JSONObject.Create(
                                                     new JProperty("description",
                                                         JSONObject.Create(
                                                             new JProperty("en", error)
                                                     ))).ToUTF8Bytes(),
                               Connection      = ConnectionType.Close
                           }.AsImmutable);

            }

            #endregion

            #region Verify HTTP Authentication

            if (RequireAuthentication)
            {

                var guessesFrom = Connection.RemoteSocket.IPAddress.ToString();

                // An address that guessed wrong too often is told to wait, whatever it
                // comes with now - but for a client certificate, which is no guess.
                if (CertificateIdentityOf(Connection, httpRequest) is null && HasGuessedTooOften(guessesFrom))
                {

                    DebugX.Log($"{nameof(WWCPWebSocketServer)} connection from {Connection.RemoteSocket}: too many sign-ins that were wrong, it is told to wait.");

                    return Task.FromResult<HTTPResponse?>(
                               new HTTPResponse.Builder(httpRequest) {
                                   HTTPStatusCode  = HTTPStatusCode.TooManyRequests,
                                   Server          = HTTPServiceName,
                                   Date            = Timestamp.Now,
                                   Connection      = ConnectionType.Close
                               }.AsImmutable);

                }

                // Who asked to be let in goes into the log, never with what: a password
                // or a one-time password in a log is one for whoever reads the log -
                // and a wrong one is often the right one mistyped, or another account's.

                #region A client certificate

                // Taken by the TLS handshake and checked against the path above:
                // security profile 3, on a port that may serve profile 2 as well.
                if (CertificateIdentityOf(Connection, httpRequest) is NetworkingNode_Id fromCertificate)
                {
                    DebugX.Log($"{nameof(WWCPWebSocketServer)} connection from {Connection.RemoteSocket} using its client certificate: '{fromCertificate}'");
                    return Task.FromResult<HTTPResponse?>(null);
                }

                #endregion

                #region HTTP Basic Authentication

                if (Connection.HTTPRequest?.Authorization is HTTPBasicAuthentication basicAuthentication)
                {

                    // Its password, or a one-time password of its login in the
                    // place of it: what a client has that knows nothing but Basic.
                    if (BasicCredentialsAreKnown(basicAuthentication, Connection.HTTPRequest))
                    {
                        DebugX.Log($"{nameof(WWCPWebSocketServer)} connection from {Connection.RemoteSocket} using authorization: '{basicAuthentication.Username}'");
                        return Task.FromResult<HTTPResponse?>(null);
                    }
                    else
                        DebugX.Log($"{nameof(WWCPWebSocketServer)} connection from {Connection.RemoteSocket} invalid authorization: '{basicAuthentication.Username}'!");

                }

                #endregion

                #region HTTP TOTP  Authentication

                else if (Connection.HTTPRequest?.Authorization is HTTPTOTPAuthentication totpAuthentication)
                {

                    if (ClientTOTPConfig.TryGetValue(totpAuthentication.Login, out var totpConfig))
                    {

                        if (TOTPIsTheOneOf(totpConfig, totpAuthentication.TOTP, Connection.TOTPTLSExporterMaterial))
                        {
                            DebugX.Log($"{nameof(WWCPWebSocketServer)} connection from {Connection.RemoteSocket} using TOTP authorization: '{totpAuthentication.Login}'");
                            return Task.FromResult<HTTPResponse?>(null);
                        }
                        else
                            DebugX.Log($"{nameof(WWCPWebSocketServer)} connection from {Connection.RemoteSocket} invalid or outdated TOTP authorization: '{totpAuthentication.Login}'!");

                    }
                    else
                        DebugX.Log($"{nameof(WWCPWebSocketServer)} connection from {Connection.RemoteSocket} invalid TOTP authorization: '{totpAuthentication.Login}'!");

                }

                #endregion

                #region A one-time password in the TOTP request header

                else if (Connection.HTTPRequest is { Authorization: null, TOTP: not null })
                {

                    if (TOTPHeaderIsTheOneOfThePath(Connection, Connection.HTTPRequest))
                    {
                        DebugX.Log($"{nameof(WWCPWebSocketServer)} connection from {Connection.RemoteSocket} using the TOTP header of: '{NodeOfThePath(Connection.HTTPRequest)}'");
                        return Task.FromResult<HTTPResponse?>(null);
                    }
                    else
                        DebugX.Log($"{nameof(WWCPWebSocketServer)} connection from {Connection.RemoteSocket} invalid or outdated TOTP header for: '{NodeOfThePath(Connection.HTTPRequest)}'!");

                }

                #endregion

                else
                    DebugX.Log($"{nameof(WWCPWebSocketServer)} connection from {Connection.RemoteSocket} missing or invalid authorization!");

                // A guess, where it came with something: counted against its address.
                if (Connection.HTTPRequest is { Authorization: not null } or { TOTP: not null })
                    CountFailedSignIn(guessesFrom);


                var unauthorized = new HTTPResponse.Builder(httpRequest) {
                                       HTTPStatusCode  = HTTPStatusCode.Unauthorized,
                                       Server          = HTTPServiceName,
                                       Date            = Timestamp.Now,
                                       Connection      = ConnectionType.Close
                                   };

                // What it may come with: "Basic" where this server has
                // passwords, "TOTP" where it has one-time passwords.
                if (ChallengeFor("WWCP") is WWWAuthenticate challenge)
                    unauthorized.WWWAuthenticate = challenge;

                return Task.FromResult<HTTPResponse?>(unauthorized.AsImmutable);

            }

            #endregion

            return Task.FromResult<HTTPResponse?>(null);

        }

        #endregion

        #region (private) HasGuessedTooOften(Client) / CountFailedSignIn(Client)

        /// <summary>
        /// Whether the given address signed in wrong as often within the last minute as it may.
        /// </summary>
        private Boolean HasGuessedTooOften(String Client)
        {

            if (MaxFailedSignInsPerMinute is not UInt32 most ||
                !failedSignIns.TryGetValue(Client, out var guesses))
            {
                return false;
            }

            var since = Timestamp.Now - TimeSpan.FromMinutes(1);

            lock (guesses)
            {

                while (guesses.Count > 0 && guesses.Peek() < since)
                    guesses.Dequeue();

                return guesses.Count >= most;

            }

        }

        /// <summary>
        /// Count a sign-in of the given address that was wrong.
        /// </summary>
        private void CountFailedSignIn(String Client)
        {

            if (MaxFailedSignInsPerMinute is null)
                return;

            var now     = Timestamp.Now;
            var since   = now - TimeSpan.FromMinutes(1);

            // Kept small: what is older than a minute says nothing any more.
            if (failedSignIns.Count > 4096)
            {
                foreach (var (address, old) in failedSignIns.ToArray())
                {
                    lock (old)
                    {
                        if (old.Count == 0 || old.Last() < since)
                            failedSignIns.TryRemove(KeyValuePair.Create(address, old));
                    }
                }
            }

            var guesses = failedSignIns.GetOrAdd(Client, _ => new Queue<DateTimeOffset>());

            lock (guesses)
            {

                while (guesses.Count > 0 && guesses.Peek() < since)
                    guesses.Dequeue();

                guesses.Enqueue(now);

            }

        }

        #endregion

        #region (protected) RegisterNewWebSocketConnection (LogTimestamp, Server, Connection, SharedSubprotocols, EventTrackingId, CancellationToken)

        /// <summary>
        /// Register the networking node behind a connection that is about to be
        /// answered with 101 Switching Protocols, before that answer is sent.
        /// </summary>
        /// <remarks>
        /// A networking node that has read its 101 may be sent a request at once,
        /// and one registered only after the 101 was unknown to exactly that
        /// request. Announcing the connection, and closing one that does not say
        /// which networking node it is, waits for the 101:
        /// see ProcessNewWebSocketConnection.
        /// </remarks>
        protected async Task RegisterNewWebSocketConnection(DateTimeOffset             LogTimestamp,
                                                            AWebSocketEndpoint         Server,
                                                            WebSocketServerConnection  Connection,
                                                            IEnumerable<String>        SharedSubprotocols,
                                                            String?                    SelectedSubprotocol,
                                                            EventTracking_Id           EventTrackingId,
                                                            CancellationToken          CancellationToken)
        {

            if (Connection.HTTPRequest is null)
                return;

            #region The networking node of the path, or else of the credentials

            var (fromPath, fromCredentials) = IdentitiesOf(Connection, Connection.HTTPRequest);

            if (fromPath.       HasValue &&
                fromCredentials.HasValue &&
                fromPath.Value != fromCredentials.Value)
            {

                // Credentials of another networking node, which this server could
                // not check itself, and whoever did let pass: not registered, and so
                // closed once the 101 has gone out, see ValidateWebSocketConnection.
                if (!MayActFor(fromCredentials.Value, fromPath.Value))
                {
                    DebugX.Log($"{nameof(WWCPWebSocketServer)} connection from {Connection.RemoteSocket}: '{fromCredentials.Value}' may not connect as '{fromPath.Value}', and is not registered!");
                    return;
                }

                Connection.TryAddCustomData(
                               WebSocketKeys.ActingNetworkingNodeId,
                               fromCredentials.Value
                           );

            }

            var networkingNodeId = fromPath ?? fromCredentials;

            #endregion


            if (networkingNodeId.HasValue)
            {

                #region Store the NetworkingNodeId within the HTTP WebSocket connection

                Connection.TryAddCustomData(
                               WebSocketKeys.NetworkingNodeId,
                               networkingNodeId.Value
                           );

                #endregion

                #region Try to get NetworkingMode from HTTP Headers and store it within the HTTP WebSocket connection

                NetworkingMode? networkingMode = null;

                if (Connection.HTTPRequest.TryGetHeaderField(WebSocketKeys.X_WWCP_NetworkingMode, out var networkingModeString) &&
                    Enum.TryParse<NetworkingMode>(networkingModeString?.ToString(), out var networkingModeFromHTTPHeader))
                {

                    networkingMode = networkingModeFromHTTPHeader;

                    Connection.TryAddCustomData(
                                   WebSocketKeys.NetworkingMode,
                                   networkingMode
                               );

                }

                #endregion


                #region Register new NetworkingNode

                // Whether an older connection of its identity had to go, Hermod
                // has decided before it got here - and closes that one itself,
                // see DuplicateIdentityOf. One it replaced is taken off the books
                // in the same step that puts this one on them: the networking
                // node is never without a connection in between, and whatever the
                // end of the replaced one sets off finds this one in its place.
                Register(networkingNodeId.Value, Connection);

                #endregion

                #region Send OnNetworkingNodeWebSocketConnectionAccepted event

                await LogEvent(
                          OnNetworkingNodeWebSocketConnectionAccepted,
                          loggingDelegate => loggingDelegate.Invoke(
                              LogTimestamp,
                              this,
                              Connection,
                              networkingNodeId.Value,
                              networkingMode,
                              SharedSubprotocols,
                              EventTrackingId,
                              CancellationToken
                          )
                      );

                #endregion

            }

        }

        #endregion

        #region (protected) ProcessNewWebSocketConnection  (LogTimestamp, Server, Connection, SharedSubprotocols, EventTrackingId, CancellationToken)

        /// <summary>
        /// The 101 has gone out: announce the networking node registered before
        /// it, or close a connection that could not be registered, because it did
        /// not say which networking node it is.
        /// </summary>
        protected async Task ProcessNewWebSocketConnection(DateTimeOffset             LogTimestamp,
                                                           AWebSocketEndpoint         Server,
                                                           WebSocketServerConnection  Connection,
                                                           IEnumerable<String>        SharedSubprotocols,
                                                           String?                    SelectedSubprotocol,
                                                           EventTracking_Id           EventTrackingId,
                                                           CancellationToken          CancellationToken)
        {

            if (Connection.HTTPRequest is null)
                return;

            if (Connection.TryGetCustomDataAs<NetworkingNode_Id>(WebSocketKeys.NetworkingNodeId, out var networkingNodeId))
            {

                #region Send OnNewNetworkingNodeWSConnection event

                await LogEvent(
                          OnNetworkingNodeNewWebSocketConnection,
                          loggingDelegate => loggingDelegate.Invoke(
                              LogTimestamp,
                              this,
                              Connection,
                              networkingNodeId,
                              Connection.TryGetCustomDataAs<NetworkingMode>(WebSocketKeys.NetworkingMode, out var networkingMode)
                                  ? networkingMode
                                  : (NetworkingMode?) null,
                              SharedSubprotocols,
                              EventTrackingId,
                              CancellationToken
                          )
                      );

                #endregion

            }

            #region else: Close connection

            else
            {

                DebugX.Log($"{nameof(WWCPWebSocketServer)} Could not get NetworkingNodeId from HTTP WebSocket connection ({Connection.RemoteSocket}): Closing connection!");

                try
                {
                    await Connection.Close(
                              WebSocketFrame.ClosingStatusCode.PolicyViolation,
                              "Could not get NetworkingNodeId from HTTP WebSocket connection!",
                              CancellationToken
                          );
                }
                catch (Exception e)
                {
                    DebugX.Log($"{nameof(WWCPWebSocketServer)} Closing HTTP WebSocket connection ({Connection.RemoteSocket}) failed: {e.Message}");
                }

            }

            #endregion

        }

        #endregion

        #region (protected) ProcessCloseMessage           (LogTimestamp, Server, Connection, Frame, EventTrackingId, StatusCode, Reason, CancellationToken)

        protected async Task ProcessCloseMessage(DateTimeOffset                    LogTimestamp,
                                                 AWebSocketEndpoint                Server,
                                                 WebSocketServerConnection         Connection,
                                                 WebSocketFrame                    Frame,
                                                 EventTracking_Id                  EventTrackingId,
                                                 WebSocketFrame.ClosingStatusCode  StatusCode,
                                                 String?                           Reason,
                                                 CancellationToken                 CancellationToken)
        {

            if (Connection.TryGetCustomDataAs<NetworkingNode_Id>(WebSocketKeys.NetworkingNodeId, out var networkingNodeId))
            {

                Forget(networkingNodeId, Connection);

                await LogEvent(
                    OnNetworkingNodeCloseMessageReceived,
                    loggingDelegate => loggingDelegate.Invoke(
                        LogTimestamp,
                        this,
                        Connection,
                        networkingNodeId,
                        EventTrackingId,
                        StatusCode,
                        Reason,
                        CancellationToken
                    )
                );

            }

        }

        #endregion

        #region (protected) ProcessTCPConnectionClosed    (LogTimestamp, Server, Connection, EventTrackingId, Reason, CancellationToken)

        /// <summary>
        /// A connection has ended, however it ended: after a close frame either
        /// way, or without one - a station that lost its power or its network,
        /// a reset, a FIN, a peer that stopped answering pings.
        /// </summary>
        protected async Task ProcessTCPConnectionClosed(DateTimeOffset             LogTimestamp,
                                                        AWebSocketEndpoint         Server,
                                                        WebSocketServerConnection  Connection,
                                                        EventTracking_Id           EventTrackingId,
                                                        String?                    Reason,
                                                        CancellationToken          CancellationToken)
        {

            if (Connection.TryGetCustomDataAs<NetworkingNode_Id>(WebSocketKeys.NetworkingNodeId, out var networkingNodeId))
            {

                Forget(networkingNodeId, Connection);

                await LogEvent(
                    OnNetworkingNodeTCPConnectionClosed,
                    loggingDelegate => loggingDelegate.Invoke(
                        LogTimestamp,
                        this,
                        Connection,
                        networkingNodeId,
                        EventTrackingId,
                        Reason,
                        CancellationToken
                    )
                );

            }

        }

        #endregion

        #region (private) Register                        (NetworkingNodeId, Connection)

        /// <summary>
        /// Make the given connection a connection to the given networking node,
        /// beside those of it Hermod still serves under their identity: those of
        /// other logins, and more than one of the same where its policy lets
        /// them be served side by side. One it no longer serves - replaced, its
        /// end not yet told - is dropped from the books here already.
        /// </summary>
        /// <remarks>
        /// The entry of a networking node is never changed, only replaced by a
        /// new one, and only if it is still the entry that was read: whoever
        /// registers or forgets a connection at the same time does not undo it.
        /// </remarks>
        private void Register(NetworkingNode_Id          NetworkingNodeId,
                              WebSocketServerConnection  Connection)
        {
            while (true)
            {

                if (connectedNetworkingNodes.TryGetValue(NetworkingNodeId, out var current))
                {

                    var kept = current.WebSocketServerConnections.
                                   Where(connection => !ReferenceEquals(connection, Connection) && StillServed(connection));

                    if (connectedNetworkingNodes.TryUpdate(
                            NetworkingNodeId,
                            new NetworkingNodeConnections(
                                NetworkingNodeId,
                                [ .. kept, Connection ]
                            ),
                            current
                        ))
                    {
                        return;
                    }

                }

                else if (connectedNetworkingNodes.TryAdd(
                             NetworkingNodeId,
                             new NetworkingNodeConnections(
                                 NetworkingNodeId,
                                 [ Connection ]
                             )
                         ))
                {
                    return;
                }

            }
        }

        #endregion

        #region (private) StillServed                     (Connection)

        /// <summary>
        /// Whether Hermod still serves the given connection: not when it was
        /// replaced by a newer one of its identity, whose end has not been told
        /// yet - Hermod takes it for dead, and off the books of its identity, in
        /// the step that lets the newer one in. A connection without an identity
        /// was never judged, and is served until it ends.
        /// </summary>
        private Boolean StillServed(WebSocketServerConnection Connection)

            => Connection.IsAlive &&
               (IdentityOf(Connection) is not String identity ||
                ConnectionsOf(identity).Any(served => ReferenceEquals(served, Connection)));

        #endregion

        #region (private) Forget                          (NetworkingNodeId, Connection)

        /// <summary>
        /// Forget the given connection to the given networking node - and no
        /// other one. A connection that was replaced by a newer one is no longer
        /// a connection to the networking node, and its end, which may well come
        /// after the newer one was registered, is not the end of the newer one.
        /// </summary>
        /// <returns>Whether the connection was one to the networking node.</returns>
        private Boolean Forget(NetworkingNode_Id          NetworkingNodeId,
                               WebSocketServerConnection  Connection)
        {

            while (connectedNetworkingNodes.TryGetValue(NetworkingNodeId, out var current) &&
                   current.WebSocketServerConnections.Any(connection => ReferenceEquals(connection, Connection)))
            {

                var rest = current.WebSocketServerConnections.Where(connection => !ReferenceEquals(connection, Connection)).ToList();

                if (rest.Count == 0
                        ? connectedNetworkingNodes.TryRemove(KeyValuePair.Create(NetworkingNodeId, current))
                        : connectedNetworkingNodes.TryUpdate(NetworkingNodeId, new NetworkingNodeConnections(NetworkingNodeId, rest), current))
                {
                    return true;
                }

            }

            return false;

        }

        #endregion

        #region (private static) ClientCertificateOf      (Connection, Request)

        /// <summary>
        /// The client certificate of the TLS handshake of the given connection.
        /// </summary>
        /// <remarks>
        /// The connection keeps it. The request does only where whoever parsed it
        /// was given it: a WebSocket server lent a connection by an HTTP server is,
        /// and one on a port of its own is not - Hermod 22768a4a parses the upgrade
        /// there without it. Read from the request alone, a certificate of a
        /// client of this server's own port was never there.
        /// </remarks>
        private static X509Certificate2? ClientCertificateOf(WebSocketServerConnection  Connection,
                                                             HTTPRequest                Request)

            => Connection.ClientCertificate ?? Request.ClientCertificate;

        #endregion

        #region (private) IsKeyPinned                     (Certificate)

        /// <summary>
        /// Whether the given client certificate was let in by its key pin, and
        /// so names no networking node - see <see cref="AcceptedByKeyPin"/>.
        /// </summary>
        private Boolean IsKeyPinned(X509Certificate2? Certificate)

            => Certificate is not null &&
               AcceptedByKeyPin?.Invoke(Certificate) == true;

        #endregion

        #region (private) CertificateIdentityOf           (Connection, Request)

        /// <summary>
        /// The networking node the client certificate of the given connection
        /// names by its common name - or null, where it has none, names none,
        /// or was let in by its key pin.
        /// </summary>
        /// <remarks>
        /// A certificate here has been taken by the TLS handshake, whose
        /// validator decided whether to trust it.
        /// </remarks>
        private NetworkingNode_Id? CertificateIdentityOf(WebSocketServerConnection  Connection,
                                                         HTTPRequest                Request)

            => ClientCertificateOf(Connection, Request) is X509Certificate2 clientCertificate &&
               !IsKeyPinned(clientCertificate)
                   ? NetworkingNode_Id.TryParse(clientCertificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false))
                   : null;

        #endregion

        #region (protected override) AuthenticateAsync    (Connection, Request, CancellationToken)

        /// <summary>
        /// Who a connection is, once the validators above let it through: the
        /// networking node its client certificate names, and otherwise whatever
        /// Hermod's WebSocket server knows - an HTTP Basic or a TOTP login.
        /// </summary>
        /// <remarks>
        /// Asked by Hermod after the validators, where this server requires
        /// authentication. Without this, a station with nothing but its client
        /// certificate was answered 401 there, after the validator had let it
        /// in. A certificate let in by its key pin names nobody here, see
        /// <see cref="AcceptedByKeyPin"/>: which networking node its key may be
        /// is the pinning application's to decide.
        /// </remarks>
        protected override Task<String?> AuthenticateAsync(WebSocketServerConnection  Connection,
                                                           HTTPRequest                Request,
                                                           CancellationToken          CancellationToken)

            => CertificateIdentityOf(Connection, Request) is NetworkingNode_Id fromCertificate
                   ? Task.FromResult<String?>(fromCertificate.ToString())
                   : Request.Authorization is HTTPBasicAuthentication basicAuthentication
                         ? Task.FromResult(BasicCredentialsAreKnown(basicAuthentication, Request)
                                               ? basicAuthentication.Username
                                               : null)
                         : base.AuthenticateAsync(Connection, Request, CancellationToken);

        #endregion

        #region (protected virtual)  BasicCredentialsAreKnown (BasicAuthentication, Request)

        /// <summary>
        /// Whether the credentials of an HTTP Basic Authentication are ones this
        /// server knows. A protocol whose passwords are no text overrides it, and
        /// finds them in the given request as they were sent.
        /// </summary>
        /// <param name="BasicAuthentication">The credentials, read as UTF-8.</param>
        /// <param name="Request">The request they came with.</param>
        protected virtual Boolean BasicCredentialsAreKnown(HTTPBasicAuthentication  BasicAuthentication,
                                                           HTTPRequest              Request)

            => BasicCredentialsAreKnown(BasicAuthentication);

        #endregion

        #region (protected override) DuplicateIdentityOf  (Connection, Request)

        /// <summary>
        /// The identity a second connection is judged by: the networking node that
        /// signed in and the one it connects as - the same one where it acts for
        /// nobody else, or where it showed no credentials and is the networking
        /// node its path names - as <see cref="SSH.WWCPSshServer.IdentityOf"/> writes
        /// it for SSH. None, where the connection names no networking node, or
        /// one its credentials may not connect as: it is not registered, and is
        /// closed once its 101 has gone out, see RegisterNewWebSocketConnection.
        /// </summary>
        protected override WebSocketDuplicateIdentity? DuplicateIdentityOf(WebSocketServerConnection  Connection,
                                                                           HTTPRequest                Request)
        {

            var (fromPath, fromCredentials) = IdentitiesOf(Connection, Request);

            if ((fromPath ?? fromCredentials) is not NetworkingNode_Id networkingNodeId)
                return null;

            var login = fromCredentials ?? networkingNodeId;

            if (login != networkingNodeId && !MayActFor(login, networkingNodeId))
                return null;

            return new WebSocketDuplicateIdentity(SSH.WWCPSshServer.IdentityOf(login, networkingNodeId));

        }

        #endregion

        #region DuplicateConnectionsOf                    (Identity)

        /// <summary>
        /// How often the given identity - see <see cref="DuplicateIdentityOf"/> -
        /// had a second connection while it was connected, by what that one got:
        /// replaced the older, after the probe or without one, was served beside
        /// it, or was refused. Each since this server was made.
        /// </summary>
        /// <param name="Identity">An identity, e.g. ["lc-1","cs001"].</param>
        public IReadOnlyDictionary<WebSocketDuplicateDecision, UInt64> DuplicateConnectionsOf(String Identity)

            => duplicateConnections.
                   Where       (counter => counter.Key.Identity == Identity).
                   ToDictionary(counter => counter.Key.Decision,
                                counter => counter.Value);

        #endregion

        #region (private) CountDuplicateConnection        (Timestamp, Server, Duplicate, CancellationToken)

        /// <summary>
        /// Count a second connection of an identity. Hermod has logged it already:
        /// the identity, the remote sockets, the login and what was decided.
        /// </summary>
        private Task CountDuplicateConnection(DateTimeOffset                Timestamp,
                                              AWebSocketEndpoint            Server,
                                              WebSocketDuplicateConnection  Duplicate,
                                              CancellationToken             CancellationToken)
        {

            duplicateConnections.AddOrUpdate(
                (Duplicate.Identity, Duplicate.Decision),
                1,
                (_, count) => count + 1
            );

            return Task.CompletedTask;

        }

        #endregion

        #region (private) IdentitiesOf                    (Connection, Request)

        /// <summary>
        /// The networking node named by the last segment of the path of the given
        /// request, and the one named by its credentials: the common name of the
        /// client certificate of its connection - unless the certificate was let
        /// in by its key pin, which names nobody - else its HTTP Basic username,
        /// else its TOTP login. A one-time password in the "TOTP" request
        /// header names nobody, and so nobody else than the path does.
        /// </summary>
        private (NetworkingNode_Id? FromPath, NetworkingNode_Id? FromCredentials) IdentitiesOf(WebSocketServerConnection  Connection,
                                                                                               HTTPRequest                Request)
        {

            var fromPath         = NodeOfThePath(Request);

            var fromCredentials  = CertificateIdentityOf(Connection, Request);

            fromCredentials    ??= Request.Authorization switch {
                                       HTTPBasicAuthentication basicAuthentication  => NetworkingNode_Id.TryParse(basicAuthentication.Username),
                                       HTTPTOTPAuthentication  totpAuthentication   => NetworkingNode_Id.TryParse(totpAuthentication.Login),
                                       _                                            => null
                                   };

            return (fromPath, fromCredentials);

        }

        #endregion

        #region (private) KnowsTheCredentialsOf           (Connection, Request)

        /// <summary>
        /// Whether this server knows the credentials the networking node of the
        /// given request is named by to be right: a client certificate, which the
        /// TLS handshake has validated, or an HTTP Basic or TOTP login of its own
        /// ClientLogins or ClientTOTPConfig - a one-time password as the password
        /// of HTTP Basic Authentication among them - whether or not it requires
        /// authentication itself. A certificate let in by its key pin is not
        /// among them: it names nobody whose credentials it could be.
        /// </summary>
        private Boolean KnowsTheCredentialsOf(WebSocketServerConnection  Connection,
                                              HTTPRequest                Request)
        {

            if (CertificateIdentityOf(Connection, Request).HasValue)
                return true;

            return Request.Authorization switch {

                       HTTPBasicAuthentication basicAuthentication
                           => BasicCredentialsAreKnown(basicAuthentication, Request),

                       HTTPTOTPAuthentication totpAuthentication
                           => ClientTOTPConfig.TryGetValue(totpAuthentication.Login, out var totpConfig) &&
                              TOTPIsTheOneOf(totpConfig, totpAuthentication.TOTP, Connection.TOTPTLSExporterMaterial),

                       null
                           => TOTPHeaderIsTheOneOfThePath(Connection, Request),

                       _   => false

                   };

        }

        #endregion

        #region (private static) NodeOfThePath            (Request)

        /// <summary>
        /// The networking node named by the last segment of the path of the
        /// given request.
        /// </summary>
        private static NetworkingNode_Id? NodeOfThePath(HTTPRequest Request)
        {

            // Percent-decoded, segment by segment, by the time it is here.
            var path = Request.Path.ToString();

            return NetworkingNode_Id.TryParse(path[(path.LastIndexOf('/') + 1)..]);

        }

        #endregion

        #region (private) TOTPHeaderIsTheOneOfThePath     (Connection, Request)

        /// <summary>
        /// Whether the given request, which has no Authorization, shows in
        /// its "TOTP" request header a one-time password of the networking
        /// node its path names: raw, or bound to its connection.
        /// </summary>
        private Boolean TOTPHeaderIsTheOneOfThePath(WebSocketServerConnection  Connection,
                                                    HTTPRequest                Request)

            => Request is { Authorization: null, TOTP: TOTPHTTPHeader totpHeader } &&
               NodeOfThePath(Request) is NetworkingNode_Id ofThePath &&
               ClientTOTPConfig.TryGetValue(ofThePath.ToString(), out var totpConfig) &&
               TOTPIsTheOneOf(totpConfig, totpHeader.Value, totpHeader.Type, Connection.TOTPTLSExporterMaterial);

        #endregion

        #region GetConnectionsFor             (DestinationId)

        /// <summary>
        /// The live connections a message for the given networking node goes over: its own, or those of the
        /// node it is reached through - where they are in the overlay network, see
        /// <see cref="WWCPConnectionExtensions.Carries"/>. None, where it cannot be reached this way: the
        /// sender is told so as of a node this server does not know.
        /// </summary>
        /// <param name="DestinationId">A networking node.</param>
        public IEnumerable<WebSocketServerConnection> GetConnectionsFor(NetworkingNode_Id DestinationId)
        {

            if (DestinationId == NetworkingNode_Id.Zero)
                return [];

            if (DestinationId == NetworkingNode_Id.Broadcast)
                return WebSocketConnections;

            // Another name of a node that is connected: its connections, whatever their mode.
            if (reachedAs.TryGetValue(DestinationId, out var itself))
                return connectedNetworkingNodes.TryGetValue(itself, out var itsConnections)
                           ? itsConnections.WebSocketServerConnections.Where(webSocketServerConnection => webSocketServerConnection.IsAlive)
                           : [];

            var nextHop = DestinationId;

            // The destination might only be reachable via a networking hop...
            if (NetworkingNode.Routing.LookupNetworkingNode(nextHop, out var reachability))
                nextHop = reachability.DestinationId;

            if (connectedNetworkingNodes.TryGetValue(nextHop, out var networkingNodeConnections))
                return networkingNodeConnections.WebSocketServerConnections.
                           Where(webSocketServerConnection => webSocketServerConnection.IsAlive &&
                                                              webSocketServerConnection.Carries(nextHop, DestinationId));

            return [];

        }

        #endregion


        // Receive data...

        #region (protected) ProcessTextMessage            (RequestTimestamp, Server, WebSocketConnection, Frame, EventTrackingId, TextMessage,   CancellationToken)

        /// <summary>
        /// Process a HTTP WebSocket text message.
        /// </summary>
        /// <param name="RequestTimestamp">The timestamp of the request.</param>
        /// <param name="Server">The HTTP WebSocket server.</param>
        /// <param name="WebSocketConnection">The HTTP WebSocket connection.</param>
        /// <param name="EventTrackingId">An optional event tracking identification.</param>
        /// <param name="Frame">The HTTP WebSocket frame.</param>
        /// <param name="TextMessage">The received text message.</param>
        /// <param name="CancellationToken">The cancellation token.</param>
        public override async Task ProcessTextMessage(DateTimeOffset             RequestTimestamp,
                                                      AWebSocketEndpoint         Server,
                                                      WebSocketServerConnection  WebSocketConnection,
                                                      EventTracking_Id           EventTrackingId,
                                                      WebSocketFrame             Frame,
                                                      String                     TextMessage,
                                                      CancellationToken          CancellationToken)
        {

            // Fire the generic OnTextMessageReceived event of the base class!
            await base.ProcessTextMessage(
                      RequestTimestamp,
                      Server,
                      WebSocketConnection,
                      EventTrackingId,
                      Frame,
                      TextMessage,
                      CancellationToken
                  );

            try
            {

                var sourceNodeId  = WebSocketConnection.TryGetCustomDataAs<NetworkingNode_Id>(WebSocketKeys.NetworkingNodeId);

                #region Initial checks

                TextMessage = TextMessage.Trim();

                if (TextMessage == "[]" ||
                    TextMessage.IsNullOrEmpty())
                {

                    await HandleErrors(
                              nameof(WWCPWebSocketServer),
                              nameof(ProcessTextMessage),
                              $"Received an empty text message from {(
                                   sourceNodeId.HasValue
                                       ? $"'{sourceNodeId}' ({WebSocketConnection.RemoteSocket})"
                                       : $"'{WebSocketConnection.RemoteSocket}"
                              )}'!"
                          );

                    return;

                }

                #endregion


                var jsonMessage   = JSONMessages.ParseArray(TextMessage);
                var timestamp     = Timestamp.Now;

                // Just for logging!
                await LogEvent(
                          OnJSONMessageReceived,
                          loggingDelegate => loggingDelegate.Invoke(
                              timestamp,
                              this,
                              WebSocketConnection,
                              RequestTimestamp,
                              EventTrackingId,
                              sourceNodeId ?? NetworkingNode_Id.Zero,
                              jsonMessage,
                              CancellationToken
                          )
                      );

                // For further processing...
                await LogEvent(
                          OnJSONMessageReceived2,
                          loggingDelegate => loggingDelegate.Invoke(
                              timestamp,
                              this,
                              WebSocketConnection,
                              RequestTimestamp,
                              EventTrackingId,
                              sourceNodeId ?? NetworkingNode_Id.Zero,
                              jsonMessage,
                              CancellationToken
                          )
                      );

            }
            catch (Exception e)
            {
                await HandleErrors(
                          nameof(WWCPWebSocketServer),
                          nameof(ProcessTextMessage),
                          e
                      );
            }

        }

        #endregion

        #region (protected) ProcessBinaryMessage          (RequestTimestamp, Server, WebSocketConnection, Frame, EventTrackingId, BinaryMessage, CancellationToken)

        /// <summary>
        /// Process a HTTP WebSocket binary message.
        /// </summary>
        /// <param name="RequestTimestamp">The timestamp of the request.</param>
        /// <param name="Server">The HTTP WebSocket server.</param>
        /// <param name="WebSocketConnection">The HTTP WebSocket connection.</param>
        /// <param name="EventTrackingId">An optional event tracking identification.</param>
        /// <param name="Frame">The HTTP WebSocket frame.</param>
        /// <param name="BinaryMessage">The received binary message.</param>
        /// <param name="CancellationToken">The cancellation token.</param>
        public override async Task ProcessBinaryMessage(DateTimeOffset             RequestTimestamp,
                                                        AWebSocketEndpoint         Server,
                                                        WebSocketServerConnection  WebSocketConnection,
                                                        EventTracking_Id           EventTrackingId,
                                                        WebSocketFrame             Frame,
                                                        Byte[]                     BinaryMessage,
                                                        CancellationToken          CancellationToken)
        {

            // Fire the generic OnBinaryMessageReceived event of the base class!
            await base.ProcessBinaryMessage(
                      RequestTimestamp,
                      Server,
                      WebSocketConnection,
                      EventTrackingId,
                      Frame,
                      BinaryMessage,
                      CancellationToken
                  );

            try
            {

                var sourceNodeId  = WebSocketConnection.TryGetCustomDataAs<NetworkingNode_Id>(WebSocketKeys.NetworkingNodeId);

                #region Initial checks

                if (BinaryMessage.Length == 0)
                {

                    await HandleErrors(
                              nameof(WWCPWebSocketServer),
                              nameof(ProcessTextMessage),
                              $"Received an empty binary message from {(
                                   sourceNodeId.HasValue
                                       ? $"'{sourceNodeId}' ({WebSocketConnection.RemoteSocket})"
                                       : $"'{WebSocketConnection.RemoteSocket}"
                              )}'!"
                          );

                    return;

                }

                #endregion

                var timestamp     = Timestamp.Now;

                // A connection whose subprotocol is CBOR has CBOR in its binary frames, and
                // nothing else: told of as CBOR as well, decoded. Any other binary frame the
                // base class told of above, and that is all.
                if (SubprotocolIsCBOR(WebSocketConnection.Subprotocol))
                {

                    if (!CBORValue.TryParse(BinaryMessage, out var cborMessage, out var cborError))
                    {

                        await HandleErrors(
                                  nameof(WWCPWebSocketServer),
                                  nameof(ProcessBinaryMessage),
                                  $"Received a binary message that is not CBOR over a CBOR connection from {(
                                       sourceNodeId.HasValue
                                           ? $"'{sourceNodeId}' ({WebSocketConnection.RemoteSocket})"
                                           : $"'{WebSocketConnection.RemoteSocket}"
                                  )}': {cborError}"
                              );

                        return;

                    }

                    // Just for logging!
                    await LogEvent(
                              OnCBORMessageReceived,
                              loggingDelegate => loggingDelegate.Invoke(
                                  timestamp,
                                  this,
                                  WebSocketConnection,
                                  RequestTimestamp,
                                  EventTrackingId,
                                  sourceNodeId ?? NetworkingNode_Id.Zero,
                                  cborMessage,
                                  CancellationToken
                              )
                          );

                    // For further processing...
                    await LogEvent(
                              OnCBORMessageReceived2,
                              loggingDelegate => loggingDelegate.Invoke(
                                  timestamp,
                                  this,
                                  WebSocketConnection,
                                  RequestTimestamp,
                                  EventTrackingId,
                                  sourceNodeId ?? NetworkingNode_Id.Zero,
                                  cborMessage,
                                  CancellationToken
                              )
                          );

                }

            }
            catch (Exception e)
            {
                await HandleErrors(
                          nameof(WWCPWebSocketServer),
                          nameof(ProcessBinaryMessage),
                          e
                      );
            }

        }

        #endregion


        // Send data...

        #region SendJSONMessage   (WebSocketConnection, JSONMessage,   RequestTimestamp, EventTrackingId, ...)

        /// <summary>
        /// Send the given JSON message.
        /// </summary>
        /// <param name="WebSocketConnection">A WebSocket connection.</param>
        /// <param name="JSONMessage">A JSON message.</param>
        /// <param name="RequestTimestamp">A request timestamp (for logging).</param>
        /// <param name="EventTrackingId">An optional event tracking identification for correlating this request with other events.</param>
        /// <param name="CancellationToken">A cancellation token.</param>
        public async Task<SentMessageResult> SendJSONMessage(WebSocketServerConnection  WebSocketConnection,
                                                             JArray                     JSONMessage,
                                                             DateTimeOffset             RequestTimestamp,
                                                             EventTracking_Id           EventTrackingId,
                                                             CancellationToken          CancellationToken = default)
        {

            try
            {

                var sentStatus = await SendTextMessage(
                                           WebSocketConnection,
                                           JSONMessage.ToString(JSONFormatting),
                                           EventTrackingId,
                                           CancellationToken
                                       );

                await LogEvent(
                          OnJSONMessageSent,
                          loggingDelegate => loggingDelegate.Invoke(
                              Timestamp.Now,
                              this,
                              WebSocketConnection,
                              RequestTimestamp,
                              EventTrackingId,
                              JSONMessage,
                              sentStatus,
                              CancellationToken
                          )
                      );

                if (sentStatus == SentStatus.Success)
                    return SentMessageResult.Success(WebSocketConnection);

                return SentMessageResult.UnknownClient();

            }
            catch (Exception e)
            {
                return SentMessageResult.TransmissionFailed(e);
            }

        }

        #endregion

        #region SendBinaryMessage (WebSocketConnection, BinaryMessage, RequestTimestamp, EventTrackingId, ...)

        /// <summary>
        /// Send the given binary message.
        /// </summary>
        /// <param name="WebSocketConnection">A WebSocket connection.</param>
        /// <param name="BinaryMessage">A binary message.</param>
        /// <param name="RequestTimestamp">A request timestamp (for logging).</param>
        /// <param name="EventTrackingId">An optional event tracking identification for correlating this request with other events.</param>
        /// <param name="CancellationToken">A cancellation token.</param>
        public async Task<SentMessageResult> SendBinaryMessage(WebSocketServerConnection  WebSocketConnection,
                                                               Byte[]                     BinaryMessage,
                                                               DateTimeOffset             RequestTimestamp,
                                                               EventTracking_Id           EventTrackingId,
                                                               CancellationToken          CancellationToken = default)
        {

            try
            {

                var sentStatus = await SendBinaryMessage(
                                           WebSocketConnection,
                                           BinaryMessage,
                                           EventTrackingId,
                                           CancellationToken
                                       );

                // Over a connection whose subprotocol is CBOR: told of as CBOR as well, after
                // the base class told of the binary frame - decoded, where anybody listens.
                if (SubprotocolIsCBOR(WebSocketConnection.Subprotocol))
                {

                    if (OnCBORMessageSent is not null)
                    {

                        if (CBORValue.TryParse(BinaryMessage, out var cborMessage, out var cborError))
                            await LogEvent(
                                      OnCBORMessageSent,
                                      loggingDelegate => loggingDelegate.Invoke(
                                          Timestamp.Now,
                                          this,
                                          WebSocketConnection,
                                          RequestTimestamp,
                                          EventTrackingId,
                                          cborMessage,
                                          sentStatus,
                                          CancellationToken
                                      )
                                  );

                        else
                            await HandleErrors(
                                      nameof(WWCPWebSocketServer),
                                      nameof(SendBinaryMessage),
                                      $"Sent a binary message that is not CBOR over a CBOR connection: {cborError}"
                                  );

                    }

                }

                if (sentStatus == SentStatus.Success)
                    return SentMessageResult.Success(WebSocketConnection);

                return SentMessageResult.UnknownClient();

            }
            catch (Exception e)
            {
                return SentMessageResult.TransmissionFailed(e);
            }

        }

        #endregion

        #region (protected) SendOnJSONMessageSent   (...)

        protected Task SendOnJSONMessageSent(DateTimeOffset            Timestamp,
                                             IWWCPWebSocketServer        Server,
                                             WebSocketServerConnection   WebSocketConnection,
                                             EventTracking_Id            EventTrackingId,
                                             DateTimeOffset            MessageTimestamp,
                                             JArray                      JSONMessage,
                                             SentStatus                  SentStatus,
                                             CancellationToken           CancellationToken)

            => LogEvent(
                   OnJSONMessageSent,
                   loggingDelegate => loggingDelegate.Invoke(
                       Timestamp,
                       Server,
                       WebSocketConnection,
                       MessageTimestamp,
                       EventTrackingId,
                       JSONMessage,
                       SentStatus,
                       CancellationToken
                   )
               );

        #endregion

        #region (private) LogEvent(Logger, LogHandler, ...)

        private new async Task LogEvent<TDelegate>(TDelegate?                                         Logger,
                                                   Func<TDelegate, Task>                              LogHandler,
                                                   [CallerArgumentExpression(nameof(Logger))] String  EventName     = "",
                                                   [CallerMemberName()]                       String  WWCPCommand   = "")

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
                    await HandleErrors(nameof(WWCPWebSocketServer), $"{WWCPCommand}.{EventName}", e);
                }
            }
        }

        #endregion

        #region (private) HandleErrors(Module, Caller, ErrorResponse)

        private Task HandleErrors(String  Module,
                                  String  Caller,
                                  String  ErrorResponse)
        {

            DebugX.Log($"{Module}.{Caller}: {ErrorResponse}");

            return Task.CompletedTask;

        }

        #endregion

        #region (private) HandleErrors(Module, Caller, ExceptionOccurred)

        private Task HandleErrors(String     Module,
                                  String     Caller,
                                  Exception  ExceptionOccurred)
        {

            DebugX.LogException(ExceptionOccurred, $"{Module}.{Caller}");

            return Task.CompletedTask;

        }

        #endregion


    }

}
