/*
 * Copyright (c) 2014-2027 GraphDefined GmbH <achim.friedland@graphdefined.com>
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

using System.Security.Authentication;
using System.Runtime.CompilerServices;
using System.Security.Cryptography.X509Certificates;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using org.GraphDefined.Vanaheimr.Illias;
using org.GraphDefined.Vanaheimr.Hermod;
using org.GraphDefined.Vanaheimr.Hermod.DNS;
using org.GraphDefined.Vanaheimr.Hermod.HTTP;
using org.GraphDefined.Vanaheimr.Hermod.Logging;
using org.GraphDefined.Vanaheimr.Hermod.Messaging;

using cloud.charging.open.protocols.WWCP.NetworkingNode;
using System.Net.Security;
using org.GraphDefined.Vanaheimr.Hermod.WebSocket;
using Microsoft.Extensions.Logging;
using org.GraphDefined.Vanaheimr.MetrologicalCBOR;

#endregion

namespace cloud.charging.open.protocols.WWCP.WebSockets
{

    /// <summary>
    /// The networking node HTTP WebSocket client runs on a networking node
    /// and connects to a CSMS to invoke methods.
    /// </summary>
    public partial class WWCPWebSocketClient : WebSocketClient,
                                               IWWCPWebSocketClient
    {

        #region Data

        /// <summary>
        /// The default HTTP user agent string.
        /// </summary>
        public new const String  DefaultHTTPUserAgent   = $"GraphDefined WWCP WebSocket Client";

        private    const String  LogfileName            = "NetworkingNodeWSClient.log";

        #endregion

        #region Properties

        /// <summary>
        /// The parent networking node.
        /// </summary>
        public INetworkingNode  NetworkingNode    { get; }

        /// <summary>
        /// The Networking Mode.
        /// </summary>
        public NetworkingMode   NetworkingMode    { get; } = NetworkingMode.Standard;

        /// <summary>
        /// Messages go over an HTTP WebSocket.
        /// </summary>
        public MessageTransport Transport
            => MessageTransport.WebSocket;

        /// <summary>
        /// Where the client connects to.
        /// </summary>
        public String           TransportDescription
            => RemoteURL.ToString();

        /// <summary>
        /// The connection made last - which may have ended since.
        /// </summary>
        public org.GraphDefined.Vanaheimr.Hermod.WebSocket.WebSocketClientConnection?  WebSocketClientConnection
            => webSocketClientConnection;

        /// <summary>
        /// The JSON formatting to use.
        /// </summary>
        public Formatting       JSONFormatting    { get; set; }
            = Formatting.None;

        /// <summary>
        /// Whether the binary frames of a connection that agreed on the given subprotocol are
        /// CBOR: told of by OnCBORMessageReceived and OnCBORMessageSent as well, decoded - as
        /// a text frame is told of by OnJSONMessageReceived after OnTextMessageReceived. None
        /// by default - which subprotocols those are is for the protocol that names them to say.
        /// </summary>
        public Func<String?, Boolean>  SubprotocolIsCBOR    { get; set; }
            = subprotocol => false;

        #endregion

        #region Events

        /// <summary>
        /// An event sent whenever a JSON message was sent.
        /// </summary>
        public     event OnWebSocketClientJSONMessageSentDelegate?         OnJSONMessageSent;

        /// <summary>
        /// An event sent whenever a JSON message was received.
        /// </summary>
        public     event OnWebSocketClientJSONMessageReceivedDelegate?     OnJSONMessageReceived;


        /// <summary>
        /// An event sent whenever a CBOR message was sent: a binary frame over a connection
        /// whose subprotocol is CBOR, see SubprotocolIsCBOR - after OnBinaryMessageSent.
        /// </summary>
        public     event OnWebSocketClientCBORMessageSentDelegate?         OnCBORMessageSent;

        /// <summary>
        /// An event sent whenever a CBOR message was received: a binary frame over a connection
        /// whose subprotocol is CBOR, see SubprotocolIsCBOR - after OnBinaryMessageReceived.
        /// </summary>
        public     event OnWebSocketClientCBORMessageReceivedDelegate?     OnCBORMessageReceived;

        #endregion

        #region Constructor(s)

        /// <summary>
        /// Create a new networking node websocket client running on a networking node
        /// and connecting to a CSMS to invoke methods.
        /// </summary>
        /// <param name="RemoteURL">The remote URL of the HTTP endpoint to connect to.</param>
        /// <param name="VirtualHostname">An optional HTTP virtual hostname.</param>
        /// <param name="Description">An optional description of this HTTP/websocket client.</param>
        /// <param name="RemoteCertificateValidator">The remote SSL/TLS certificate validator.</param>
        /// <param name="LocalCertificateSelector">A delegate to select a TLS client certificate.</param>
        /// <param name="ClientCert">The SSL/TLS client certificate to use for HTTP authentication.</param>
        /// <param name="HTTPUserAgent">The HTTP user agent identification.</param>
        /// <param name="URLPathPrefix">An optional default URL path prefix.</param>
        /// <param name="HTTPAuthentication">The WebService-Security username/password.</param>
        /// <param name="RequestTimeout">An optional Request timeout.</param>
        /// <param name="TransmissionRetryDelay">The delay between transmission retries.</param>
        /// <param name="MaxNumberOfRetries">The maximum number of transmission retries for HTTP request.</param>
        /// <param name="LoggingPath">The logging path.</param>
        /// <param name="LoggingContext">An optional context for logging client methods.</param>
        /// <param name="LogfileCreator">A delegate to create a log file from the given context and log file name.</param>
        /// <param name="HTTPLogger">A HTTP logger.</param>
        /// <param name="DNSClient">The DNS client to use.</param>
        public WWCPWebSocketClient(INetworkingNode                                                 NetworkingNode,
                                   URL                                                             URL,
                                   I18NString?                                                     Description                      = null,

                                   NetworkingMode?                                                 NetworkingMode                   = null,

                                   HTTPHostname?                                                   VirtualHostname                  = null,
                                   String?                                                         HTTPUserAgent                    = DefaultHTTPUserAgent,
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
                                   ILoggerFactory?                                                 LoggerFactory                    = null)

            : base(URL,
                   Description,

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
                   LoggerFactory)

        {

            this.NetworkingNode           = NetworkingNode;
            this.NetworkingMode           = NetworkingMode ?? WWCP.NetworkingNode.NetworkingMode.Standard;

            //this.Logger                   = new ChargePointwebsocketClient.CPClientLogger(this,
            //                                                                         LoggingPath,
            //                                                                         LoggingContext,
            //                                                                         LogfileCreator);

        }

        #endregion


        #region (override) ProcessTextMessage   (RequestTimestamp, Connection, Frame, EventTrackingId, TextMessage,   CancellationToken)

        /// <summary>
        /// Process a HTTP WebSocket text message: told of as text first, by the base
        /// class, and then as JSON.
        /// </summary>
        /// <param name="RequestTimestamp">The timestamp of the request.</param>
        /// <param name="Connection">The HTTP WebSocket connection.</param>
        /// <param name="Frame">The HTTP WebSocket frame.</param>
        /// <param name="EventTrackingId">An optional event tracking identification.</param>
        /// <param name="TextMessage">The received text message.</param>
        /// <param name="CancellationToken">The cancellation token.</param>
        public override async Task ProcessTextMessage(DateTimeOffset                                                         RequestTimestamp,
                                                      org.GraphDefined.Vanaheimr.Hermod.WebSocket.WebSocketClientConnection  Connection,
                                                      org.GraphDefined.Vanaheimr.Hermod.WebSocket.WebSocketFrame             Frame,
                                                      EventTracking_Id                                                       EventTrackingId,
                                                      String                                                                 TextMessage,
                                                      CancellationToken                                                      CancellationToken)
        {

            // Fire the generic OnTextMessageReceived event of the base class!
            await base.ProcessTextMessage(
                      RequestTimestamp,
                      Connection,
                      Frame,
                      EventTrackingId,
                      TextMessage,
                      CancellationToken
                  );

            try
            {

                var sourceNodeId = Connection.TryGetCustomDataAs<NetworkingNode_Id>(WebSocketKeys.NetworkingNodeId);

                #region Initial checks

                if (TextMessage == "[]" ||
                    TextMessage.IsNullOrEmpty())
                {

                    await HandleErrors(
                              nameof(WWCPWebSocketClient),
                              nameof(ProcessTextMessage),
                              $"Received an empty text message from {(
                                   sourceNodeId.HasValue
                                       ? $"'{sourceNodeId}' ({Connection.RemoteSocket})"
                                       : $"'{Connection.RemoteSocket}"
                              )}'!"
                          );

                    return;

                }

                #endregion


                var jsonMessage = JSONMessages.ParseArray(TextMessage);

                if (webSocketClientConnection is { } connection)
                    await LogEvent(
                          OnJSONMessageReceived,
                          loggingDelegate => loggingDelegate.Invoke(
                              Timestamp.Now,
                              this,
                              connection,
                              EventTrackingId,
                              RequestTimestamp,
                              sourceNodeId ?? NetworkingNode_Id.Zero,
                              jsonMessage,
                              CancellationToken
                          )
                      );

            }
            catch (Exception e)
            {
                await HandleErrors(
                          nameof(WWCPWebSocketClient),
                          nameof(ProcessTextMessage),
                          e
                      );
            }

        }

        #endregion

        #region (override) ProcessBinaryMessage (RequestTimestamp, Connection, Frame, EventTrackingId, BinaryMessage, CancellationToken)

        /// <summary>
        /// Process a HTTP WebSocket binary message: told of as a binary message first, by
        /// the base class, and then - over a connection whose subprotocol is CBOR - as CBOR.
        /// </summary>
        /// <param name="RequestTimestamp">The timestamp of the request.</param>
        /// <param name="Connection">The HTTP WebSocket connection.</param>
        /// <param name="Frame">The HTTP WebSocket frame.</param>
        /// <param name="EventTrackingId">An optional event tracking identification.</param>
        /// <param name="BinaryMessage">The received binary message.</param>
        /// <param name="CancellationToken">The cancellation token.</param>
        public override async Task ProcessBinaryMessage(DateTimeOffset                                                         RequestTimestamp,
                                                        org.GraphDefined.Vanaheimr.Hermod.WebSocket.WebSocketClientConnection  Connection,
                                                        org.GraphDefined.Vanaheimr.Hermod.WebSocket.WebSocketFrame             Frame,
                                                        EventTracking_Id                                                       EventTrackingId,
                                                        Byte[]                                                                 BinaryMessage,
                                                        CancellationToken                                                      CancellationToken)
        {

            // Fire the generic OnBinaryMessageReceived event of the base class!
            await base.ProcessBinaryMessage(
                      RequestTimestamp,
                      Connection,
                      Frame,
                      EventTrackingId,
                      BinaryMessage,
                      CancellationToken
                  );

            try
            {

                var sourceNodeId = Connection.TryGetCustomDataAs<NetworkingNode_Id>(WebSocketKeys.NetworkingNodeId);

                #region Initial checks

                if (BinaryMessage.Length == 0)
                {

                    await HandleErrors(
                              nameof(WWCPWebSocketClient),
                              nameof(ProcessBinaryMessage),
                              $"Received an empty binary message from {(
                                   sourceNodeId.HasValue
                                       ? $"'{sourceNodeId}' ({Connection.RemoteSocket})"
                                       : $"'{Connection.RemoteSocket}"
                              )}'!"
                          );

                    return;

                }

                #endregion


                // A connection whose subprotocol is CBOR has CBOR in its binary frames, and
                // nothing else: told of as CBOR as well, decoded. Any other binary frame the
                // base class told of already, and that is all.
                if (SubprotocolIsCBOR(Connection.Subprotocol))
                {

                    if (!CBORValue.TryParse(BinaryMessage, out var cborMessage, out var cborError))
                    {

                        await HandleErrors(
                                  nameof(WWCPWebSocketClient),
                                  nameof(ProcessBinaryMessage),
                                  $"Received a binary message that is not CBOR over a CBOR connection from {(
                                       sourceNodeId.HasValue
                                           ? $"'{sourceNodeId}' ({Connection.RemoteSocket})"
                                           : $"'{Connection.RemoteSocket}"
                                  )}': {cborError}"
                              );

                        return;

                    }

                    await LogEvent(
                              OnCBORMessageReceived,
                              loggingDelegate => loggingDelegate.Invoke(
                                  Timestamp.Now,
                                  this,
                                  Connection,
                                  EventTrackingId,
                                  RequestTimestamp,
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
                          nameof(WWCPWebSocketClient),
                          nameof(ProcessBinaryMessage),
                          e
                      );
            }

        }

        #endregion


        #region SendJSONMessage         (JSONMessage, ...)

        /// <summary>
        /// Send (and forget) the given JSON OCPP request message.
        /// </summary>
        /// <param name="JSONMessage">A JSON OCPP request message.</param>
        public async Task<SentMessageResult> SendJSONMessage(JArray             JSONMessage,
                                                             DateTimeOffset     MessageTimestamp,
                                                             EventTracking_Id   EventTrackingId,
                                                             CancellationToken  CancellationToken   = default)
        {

            try
            {

                var sentStatus = await SendTextMessage(
                                           JSONMessage.ToString(JSONFormatting),
                                           EventTrackingId,
                                           CancellationToken
                                       );

                if (webSocketClientConnection is { } connection)
                    await LogEvent(
                          OnJSONMessageSent,
                          loggingDelegate => loggingDelegate.Invoke(
                              Timestamp.Now,
                              this,
                              connection,
                              EventTrackingId,
                              MessageTimestamp,
                              JSONMessage,
                              sentStatus,
                              CancellationToken
                          )
                      );

                return sentStatus switch {
                           org.GraphDefined.Vanaheimr.Hermod.WebSocket.SentStatus.Success  => SentMessageResult.Success(webSocketClientConnection),
                           org.GraphDefined.Vanaheimr.Hermod.WebSocket.SentStatus.Error    => SentMessageResult.Unknown(),
                           _                                                               => SentMessageResult.Unknown(),
                       };

            }
            catch (Exception e)
            {
                return SentMessageResult.TransmissionFailed(e, webSocketClientConnection);
            }

        }

        #endregion

        #region SendBinaryMessage       (BinaryMessage, ...)

        /// <summary>
        /// Send (and forget) the given binary OCPP request message.
        /// </summary>
        /// <param name="BinaryRequestMessage">A binary OCPP request message.</param>
        public async Task<SentMessageResult> SendBinaryMessage(Byte[]             BinaryMessage,
                                                               DateTimeOffset     MessageTimestamp,
                                                               EventTracking_Id   EventTrackingId,
                                                               CancellationToken  CancellationToken   = default)
        {

            try
            {

                //BinaryRequestMessage.NetworkingMode = NetworkingMode;
                //RequestMessage.RequestTimeout ??= RequestMessage.RequestTimestamp + (RequestTimeout ?? DefaultRequestTimeout);

                //var binaryMessage  = BinaryRequestMessage.ToByteArray();

                var sentStatus = await SendBinaryMessage(
                                           BinaryMessage,
                                           EventTrackingId,
                                           CancellationToken
                                       );

                // Over a connection whose subprotocol is CBOR: told of as CBOR as well, after
                // the base class told of the binary frame - decoded, where anybody listens.
                if (webSocketClientConnection is { } connection &&
                    SubprotocolIsCBOR(connection.Subprotocol))
                {

                    if (OnCBORMessageSent is not null)
                    {

                        if (CBORValue.TryParse(BinaryMessage, out var cborMessage, out var cborError))
                            await LogEvent(
                                      OnCBORMessageSent,
                                      loggingDelegate => loggingDelegate.Invoke(
                                          Timestamp.Now,
                                          this,
                                          connection,
                                          EventTrackingId,
                                          MessageTimestamp,
                                          cborMessage,
                                          sentStatus,
                                          CancellationToken
                                      )
                                  );

                        else
                            await HandleErrors(
                                      nameof(WWCPWebSocketClient),
                                      nameof(SendBinaryMessage),
                                      $"Sent a binary message that is not CBOR over a CBOR connection: {cborError}"
                                  );

                    }

                }

                return sentStatus switch {
                           org.GraphDefined.Vanaheimr.Hermod.WebSocket.SentStatus.Success  => SentMessageResult.Success(webSocketClientConnection),
                           org.GraphDefined.Vanaheimr.Hermod.WebSocket.SentStatus.Error    => SentMessageResult.Unknown(),
                           _                                                               => SentMessageResult.Unknown(),
                       };

            }
            catch (Exception e)
            {
                return SentMessageResult.TransmissionFailed(e, webSocketClientConnection);
            }

        }

        #endregion



        #region (private) LogEvent(Logger, LogHandler, ...)

        private Task LogEvent<TDelegate>(TDelegate?                                         Logger,
                                         Func<TDelegate, Task>                              LogHandler,
                                         [CallerArgumentExpression(nameof(Logger))] String  EventName     = "",
                                         [CallerMemberName()]                       String  OCPPCommand   = "")

            where TDelegate : Delegate

                => LogEvent(
                       nameof(WWCPWebSocketClient),
                       Logger,
                       LogHandler,
                       EventName,
                       OCPPCommand
                   );

        #endregion

        #region (private) HandleErrors(Module, Caller, ErrorResponse)

        private new Task HandleErrors(String  Module,
                                      String  Caller,
                                      String  ErrorResponse)
        {

            DebugX.Log($"{Module}.{Caller}: {ErrorResponse}");

            return Task.CompletedTask;

        }

        #endregion

        #region (private) HandleErrors(Module, Caller, ExceptionOccurred)

        private new Task HandleErrors(String     Module,
                                      String     Caller,
                                      Exception  ExceptionOccurred)
        {

            DebugX.LogException(ExceptionOccurred, $"{Module}.{Caller}");

            return Task.CompletedTask;

        }

        #endregion


    }

}
