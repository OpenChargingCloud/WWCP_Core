/*
 * Copyright (c) 2014-2026 GraphDefined GmbH <achim.friedland@graphdefined.com>
 * This file is part of WWCP Core <https://github.com/GraphDefined/WWCP_Core>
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

using NUnit.Framework;

using org.GraphDefined.Vanaheimr.Hermod;
using org.GraphDefined.Vanaheimr.Hermod.HTTP;
using org.GraphDefined.Vanaheimr.Hermod.WebSocket;

using cloud.charging.open.protocols.WWCP.SSH;
using cloud.charging.open.protocols.WWCP.NetworkingNode;
using cloud.charging.open.protocols.WWCP.WebSockets;

#endregion

namespace cloud.charging.open.protocols.WWCP.UnitTests.WebSockets
{

    /// <summary>
    /// What a second connection of a networking node gets while the first is
    /// still there (white paper "EVQI Transport", chapter 12): by default, the
    /// first is probed with a ping, and keeps the networking node where it
    /// answers. The identity a second connection is judged by is the pair of
    /// who signed in and the networking node it connects as - as over SSH.
    /// </summary>
    [TestFixture]
    public class DuplicateConnectionTests
    {

        #region (class) Node

        /// <summary>
        /// A networking node of no particular kind.
        /// </summary>
        private sealed class Node : AWWCPNetworkingNode
        {
            public Node()
                : base(NetworkingNode_Id.Parse("csms"))
            { }
        }

        #endregion

        #region Data

        private static readonly  NetworkingNode_Id     CS001     = NetworkingNode_Id.Parse("CS001");
        private static readonly  NetworkingNode_Id     CS002     = NetworkingNode_Id.Parse("CS002");
        private static readonly  NetworkingNode_Id     LC001     = NetworkingNode_Id.Parse("LC001");

        private readonly         String                password  = $"pw-{Guid.NewGuid():N}";

        private                  WWCPWebSocketServer?  server;
        private                  IPPort                port;

        private readonly         List<RawWebSocketClient>  clients  = [];

        #endregion

        #region TearDown()

        [TearDown]
        public async Task TearDown()
        {

            foreach (var client in clients)
                client.Dispose();

            clients.Clear();

            if (server is not null)
            {
                await server.Shutdown();
                await server.DisposeAsync();
            }

            server = null;

        }

        #endregion


        #region ALiveStation_KeepsItsConnection_AndTheNewcomerIsRefusedWith409()

        /// <summary>
        /// A station that answers the probe is alive, and keeps its connection:
        /// whoever comes with its credentials as well - the same station after a
        /// reset its old connection did not notice, or somebody who has them and
        /// should not - is refused, and told when to try again.
        /// </summary>
        [Test, CancelAfter(30_000)]
        public async Task ALiveStation_KeepsItsConnection_AndTheNewcomerIsRefusedWith409()
        {

            await Start();

            var older = await Connect($"/{CS001}", Basic(CS001), AnswerPings: true);
            var newer = await Connect($"/{CS001}", Basic(CS001), AnswerPings: true);

            Assert.Multiple(() => {

                Assert.That(older.StatusCode,                      Is.EqualTo(101));
                Assert.That(newer.StatusCode,                      Is.EqualTo(409));
                Assert.That(Int32.TryParse(newer.HeaderValue("Retry-After"), out var retryAfter) && retryAfter >= 30, Is.True,
                            "The newcomer was not told when to try again.");

                Assert.That(PortsOfTheConnectionsTo(CS001),        Is.EqualTo(new[] { older.LocalPort }),
                            "The station's live connection is not the one the server sends to.");

                Assert.That(server!.DuplicateConnectionsOf(WWCPSshServer.IdentityOf(CS001, CS001)),
                            Is.EqualTo(new Dictionary<WebSocketDuplicateDecision, UInt64> { [WebSocketDuplicateDecision.Refused] = 1 }),
                            "The refusal was not counted for the station.");

            });

        }

        #endregion

        #region ASilentStation_IsReplaced_AndClosedAsUnresponsive()

        /// <summary>
        /// A station whose old connection is gone without the server having
        /// noticed - it does not answer the probe - connects again, and is
        /// served: the old connection is closed as unresponsive (4001).
        /// </summary>
        [Test, CancelAfter(30_000)]
        public async Task ASilentStation_IsReplaced_AndClosedAsUnresponsive()
        {

            await Start(server => server.ProbeTimeout = TimeSpan.FromMilliseconds(300));

            var older = await Connect($"/{CS001}", Basic(CS001), AnswerPings: false);
            var newer = await Connect($"/{CS001}", Basic(CS001), AnswerPings: true);

            Assert.That(newer.StatusCode, Is.EqualTo(101));

            var closedWith = await older.Closed.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Multiple(() => {

                Assert.That(closedWith, Is.EqualTo((UInt16) WebSocketFrame.ClosingStatusCode.Unresponsive));

                Assert.That(PortsOfTheConnectionsTo(CS001), Is.EqualTo(new[] { newer.LocalPort }),
                            "The server still sends to the station's silent connection.");

                Assert.That(server!.DuplicateConnectionsOf(WWCPSshServer.IdentityOf(CS001, CS001)),
                            Is.EqualTo(new Dictionary<WebSocketDuplicateDecision, UInt64> { [WebSocketDuplicateDecision.ReplacedUnresponsive] = 1 }));

            });

        }

        #endregion

        #region UnderReplace_TheOlderConnectionIsClosedAsSuperseded()

        /// <summary>
        /// Newest wins, where the server says so: the older connection is closed
        /// as superseded (4000), alive or not.
        /// </summary>
        [Test, CancelAfter(30_000)]
        public async Task UnderReplace_TheOlderConnectionIsClosedAsSuperseded()
        {

            await Start(server => server.DuplicatePolicy = WebSocketDuplicatePolicy.Replace);

            var older = await Connect($"/{CS001}", Basic(CS001), AnswerPings: true);
            var newer = await Connect($"/{CS001}", Basic(CS001), AnswerPings: true);

            Assert.That(newer.StatusCode, Is.EqualTo(101));

            var closedWith = await older.Closed.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Multiple(() => {

                Assert.That(closedWith, Is.EqualTo((UInt16) WebSocketFrame.ClosingStatusCode.Superseded));

                Assert.That(PortsOfTheConnectionsTo(CS001), Is.EqualTo(new[] { newer.LocalPort }));

            });

        }

        #endregion

        #region AStationAndALocalControllerForIt_AreServedSideBySide()

        /// <summary>
        /// A station connected itself, and a local controller connects for it as
        /// well: two logins, so no duplicate - the networking node alone would
        /// refuse the one while the other is there.
        /// </summary>
        [Test, CancelAfter(30_000)]
        public async Task AStationAndALocalControllerForIt_AreServedSideBySide()
        {

            await Start();

            server!.AllowToActFor(LC001, [ CS001 ]);

            var itself  = await Connect($"/{CS001}", Basic(CS001), AnswerPings: true);
            var forIt   = await Connect($"/{CS001}", Basic(LC001), AnswerPings: true);

            Assert.Multiple(() => {

                Assert.That(itself.StatusCode, Is.EqualTo(101));
                Assert.That(forIt. StatusCode, Is.EqualTo(101));

                Assert.That(PortsOfTheConnectionsTo(CS001), Is.EquivalentTo(new[] { itself.LocalPort, forIt.LocalPort }));

                Assert.That(server.DuplicateConnectionsOf(WWCPSshServer.IdentityOf(CS001, CS001)), Is.Empty);
                Assert.That(server.DuplicateConnectionsOf(WWCPSshServer.IdentityOf(LC001, CS001)), Is.Empty);

            });

        }

        #endregion

        #region ALocalController_ConnectsSeveralStations_UnderItsOneLogin()

        /// <summary>
        /// A local controller connects each of its stations under its one login:
        /// one login, but other networking nodes, so no duplicate - the login
        /// alone would refuse the second station.
        /// </summary>
        [Test, CancelAfter(30_000)]
        public async Task ALocalController_ConnectsSeveralStations_UnderItsOneLogin()
        {

            await Start();

            server!.AllowToActFor(LC001, [ CS001, CS002 ]);

            var first   = await Connect($"/{CS001}", Basic(LC001), AnswerPings: true);
            var second  = await Connect($"/{CS002}", Basic(LC001), AnswerPings: true);

            Assert.Multiple(() => {
                Assert.That(first. StatusCode,               Is.EqualTo(101));
                Assert.That(second.StatusCode,               Is.EqualTo(101));
                Assert.That(server.ConnectedNetworkingNodeIds, Is.EquivalentTo(new[] { CS001, CS002 }));
            });

        }

        #endregion

        #region ALocalControllersSecondConnectionForAStation_IsADuplicate()

        /// <summary>
        /// The same login as the same networking node is the same pair: a local
        /// controller's second connection for a station, while the first
        /// answers, is refused.
        /// </summary>
        [Test, CancelAfter(30_000)]
        public async Task ALocalControllersSecondConnectionForAStation_IsADuplicate()
        {

            await Start();

            server!.AllowToActFor(LC001, [ CS001 ]);

            var first   = await Connect($"/{CS001}", Basic(LC001), AnswerPings: true);
            var second  = await Connect($"/{CS001}", Basic(LC001), AnswerPings: true);

            Assert.Multiple(() => {
                Assert.That(first. StatusCode, Is.EqualTo(101));
                Assert.That(second.StatusCode, Is.EqualTo(409));
                Assert.That(server.DuplicateConnectionsOf(WWCPSshServer.IdentityOf(LC001, CS001)),
                            Is.EqualTo(new Dictionary<WebSocketDuplicateDecision, UInt64> { [WebSocketDuplicateDecision.Refused] = 1 }));
            });

        }

        #endregion

        #region AnotherSpellingOfTheStation_IsTheSameStation()

        /// <summary>
        /// Networking node identifications compare without regard to case: a
        /// station's name in other letters opens no second connection beside a
        /// live one.
        /// </summary>
        [Test, CancelAfter(30_000)]
        public async Task AnotherSpellingOfTheStation_IsTheSameStation()
        {

            await Start(RequireAuthentication: false);

            var older = await Connect($"/{CS001}",                               AnswerPings: true);
            var newer = await Connect($"/{CS001.ToString().ToLowerInvariant()}", AnswerPings: true);

            Assert.Multiple(() => {
                Assert.That(older.StatusCode, Is.EqualTo(101));
                Assert.That(newer.StatusCode, Is.EqualTo(409));
            });

        }

        #endregion

        #region UnderParallel_ConnectionsAreServedSideBySide_UpToMaxPerIdentity()

        [Test, CancelAfter(30_000)]
        public async Task UnderParallel_ConnectionsAreServedSideBySide_UpToMaxPerIdentity()
        {

            await Start(server => {
                server.DuplicatePolicy = WebSocketDuplicatePolicy.Parallel;
                server.MaxPerIdentity  = 2;
            });

            var first   = await Connect($"/{CS001}", Basic(CS001), AnswerPings: true);
            var second  = await Connect($"/{CS001}", Basic(CS001), AnswerPings: true);
            var third   = await Connect($"/{CS001}", Basic(CS001), AnswerPings: true);

            Assert.Multiple(() => {

                Assert.That(first. StatusCode, Is.EqualTo(101));
                Assert.That(second.StatusCode, Is.EqualTo(101));
                Assert.That(third. StatusCode, Is.EqualTo(409));

                Assert.That(PortsOfTheConnectionsTo(CS001), Is.EquivalentTo(new[] { first.LocalPort, second.LocalPort }));

                Assert.That(server!.DuplicateConnectionsOf(WWCPSshServer.IdentityOf(CS001, CS001)),
                            Is.EqualTo(new Dictionary<WebSocketDuplicateDecision, UInt64> {
                                [WebSocketDuplicateDecision.ServedAlongside]  = 1,
                                [WebSocketDuplicateDecision.RefusedOverLimit] = 1
                            }));

            });

        }

        #endregion


        #region (private) Start(Configure = null, RequireAuthentication = true)

        private async Task Start(Action<WWCPWebSocketServer>?  Configure               = null,
                                 Boolean                       RequireAuthentication   = true)
        {

            server  = await TestPorts.Start(freePort => {

                var server = new WWCPWebSocketServer(
                                 new Node(),
                                 HTTPPort:               freePort,
                                 RequireAuthentication:  RequireAuthentication,
                                 SecWebSocketProtocols:  [ "ocpp2.1" ],
                                 DisableWebSocketPings:  true
                             );

                server.AddOrUpdateHTTPBasicAuth(CS001, password);
                server.AddOrUpdateHTTPBasicAuth(CS002, password);
                server.AddOrUpdateHTTPBasicAuth(LC001, password);

                Configure?.Invoke(server);

                return server;

            });

            port    = server.IPPort;

        }

        #endregion

        #region (private) Connect(PathAndQuery, Authorization = null, AnswerPings)

        /// <summary>
        /// Connect, and read the server's frames from then on - answering its
        /// pings, as a station does that is alive, or not.
        /// </summary>
        private async Task<RawWebSocketClient> Connect(String   PathAndQuery,
                                                       String?  Authorization   = null,
                                                       Boolean  AnswerPings     = true)
        {

            var client = await RawWebSocketClient.Upgrade(port, PathAndQuery, Authorization);

            clients.Add(client);

            if (client.StatusCode == 101)
                client.Read(AnswerPings);

            return client;

        }

        #endregion

        #region (private) Basic(NetworkingNodeId)

        /// <summary>
        /// The right HTTP Basic credentials of the given networking node.
        /// </summary>
        private String Basic(NetworkingNode_Id NetworkingNodeId)
            => HTTPBasicAuthentication.Create(NetworkingNodeId.ToString(), password).HTTPText;

        #endregion

        #region (private) PortsOfTheConnectionsTo(NetworkingNodeId)

        /// <summary>
        /// The remote ports of the connections the server has to the given
        /// networking node.
        /// </summary>
        private IEnumerable<IPPort> PortsOfTheConnectionsTo(NetworkingNode_Id NetworkingNodeId)

            => server!.ConnectedNetworkingNodes.
                       Where     (networkingNode => networkingNode.DestinationNodeId == NetworkingNodeId).
                       SelectMany(networkingNode => networkingNode.WebSocketServerConnections).
                       Select    (connection     => connection.RemoteSocket.Port).
                       ToArray();

        #endregion

    }

}
