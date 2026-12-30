/*
 * Copyright (c) 2014-2026 GraphDefined GmbH <achim.friedland@graphdefined.com>
 * This file is part of WWCP Core <https://github.com/OpenChargingCloud/WWCP_Core>
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *     http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

#region Usings

using System.Collections.Concurrent;

using NUnit.Framework;

using Newtonsoft.Json.Linq;

using org.GraphDefined.Vanaheimr.Illias;
using org.GraphDefined.Vanaheimr.Hermod;
using org.GraphDefined.Vanaheimr.Hermod.DNS;
using org.GraphDefined.Vanaheimr.Hermod.SSH;
using org.GraphDefined.Vanaheimr.Hermod.SSH.Client;
using org.GraphDefined.Vanaheimr.Hermod.SSH.Server;
using org.GraphDefined.Vanaheimr.Hermod.Messaging;
using org.GraphDefined.Vanaheimr.Hermod.WebSocket;

using cloud.charging.open.protocols.WWCP.SSH;
using cloud.charging.open.protocols.WWCP.WebSockets;
using cloud.charging.open.protocols.WWCP.NetworkingNode;
using cloud.charging.open.protocols.WWCP.UnitTests.WebSockets;

#endregion

namespace cloud.charging.open.protocols.WWCP.UnitTests.SSH
{

    /// <summary>
    /// Networking nodes over an SSH subsystem: a CSMS serving "wwcp@open.charging.cloud" with a
    /// <see cref="WWCPSshServer"/> behind a Hermod SSH server, and charging stations connecting with a
    /// <see cref="WWCPSshClient"/>. Who a station is, what it may connect as, which of its connections is
    /// the one, how it networks - and messages both ways.
    /// </summary>
    [TestFixture]
    public class SshTransportTests
    {

        #region (class) Node

        /// <summary>
        /// A networking node of no particular kind.
        /// </summary>
        private sealed class Node(String Id, IDNSClient? DNSClient = null) : AWWCPNetworkingNode(NetworkingNode_Id.Parse(Id),
                                                                                                 DisableSendHeartbeats:    true,
                                                                                                 DisableMaintenanceTasks:  true,
                                                                                                 DNSClient:                DNSClient)
        { }

        #endregion

        #region (class) LoopbackDNS

        /// <summary>
        /// A DNS client that answers every name with 127.0.0.1, and counts what it was asked: a name the
        /// operating system does not know reaches the test's SSH server only through it.
        /// </summary>
        private sealed class LoopbackDNS : IDNSClient
        {

            private Int32 asked;

            public Int32 Asked
                => Volatile.Read(ref asked);

            public Task<DNSInfo> Query(DomainName                           DomainName,
                                       IEnumerable<DNSResourceRecordTypes>  ResourceRecordTypes,
                                       TimeSpan?                            Timeout             = null,
                                       Boolean?                             RecursionDesired    = true,
                                       Boolean?                             ForceUpdate         = false,
                                       CancellationToken                    CancellationToken   = default)

                => Query(DNSServiceName.Parse(DomainName.FullName), ResourceRecordTypes, Timeout, RecursionDesired, ForceUpdate, CancellationToken);

            public Task<DNSInfo> Query(DNSServiceName                       DNSServiceName,
                                       IEnumerable<DNSResourceRecordTypes>  ResourceRecordTypes,
                                       TimeSpan?                            Timeout             = null,
                                       Boolean?                             RecursionDesired    = true,
                                       Boolean?                             ForceUpdate         = false,
                                       CancellationToken                    CancellationToken   = default)
            {

                Interlocked.Increment(ref asked);

                return Task.FromResult(new DNSInfo(
                           new DNSServerConfig(IPv4Address.Localhost, IPPort.Parse(53)),
                           QueryId:                0,
                           IsAuthoritativeAnswer:  true,
                           IsTruncated:            false,
                           RecursionDesired:       true,
                           RecursionAvailable:     true,
                           ResponseCode:           DNSResponseCodes.NoError,
                           Answers:                ResourceRecordTypes.Contains(DNSResourceRecordTypes.A)
                                                       ? [ new A(DNSServiceName, DNSQueryClasses.IN, TimeSpan.FromMinutes(1), IPv4Address.Localhost) ]
                                                       : [],
                           Authorities:            [],
                           AdditionalRecords:      [],
                           IsValid:                true,
                           IsTimeout:              false,
                           Timeout:                TimeSpan.FromSeconds(5),
                           Runtime:                TimeSpan.Zero
                       ));

            }

            public void Dispose()
            { }

            public ValueTask DisposeAsync()
                => ValueTask.CompletedTask;

            public override String ToString()
                => nameof(LoopbackDNS);

        }

        #endregion

        #region Data

        private static readonly NetworkingNode_Id  csmsId      = NetworkingNode_Id.Parse("csms");
        private static readonly NetworkingNode_Id  cs001       = NetworkingNode_Id.Parse("CS001");
        private static readonly NetworkingNode_Id  cs002       = NetworkingNode_Id.Parse("CS002");

        private readonly ISshHostKey               hostKey     = SshHostKey.GenerateEd25519();
        private readonly ISshHostKey               stationKey  = SshHostKey.GenerateEd25519();

        private Node?                              csms;
        private WWCPSshServer?                     sshServer;
        private SshServer?                         listener;
        private IPPort                             port;

        private readonly List<Node>                stations    = [];

        #endregion

        #region SetUp() / TearDown()

        [SetUp]
        public async Task SetUp()
        {

            csms       = new Node("csms");
            sshServer  = csms.AttachSshServer(new WWCPSshServer(csms));
            listener   = await TestPorts.OnAFreePort(Listen);
            port       = listener.LocalEndPoint.Port;

        }

        [TearDown]
        public async Task TearDown()
        {

            foreach (var station in stations)
                await station.Stop();

            stations.Clear();

            if (csms is not null)
                await csms.Stop();

            if (listener is not null)
                await listener.DisposeAsync();

        }

        #endregion

        #region (private) Helpers

        private async Task<SshServer> Listen(IPPort Port)
        {

            var server = new SshServer(new SshServerOptions {
                             HostKeys       = [ hostKey ],
                             Authenticator  = SshUserAuthenticator.ForAuthorizedKeys(stationKey.PublicKeyBlob),
                             Subsystems     = (session, name, ct) => ValueTask.FromResult(name == WWCPSshServer.WWCPSubsystem ? sshServer!.Handler : null)
                         });

            try
            {
                await server.StartAsync(new IPSocket(IPv4Address.Localhost, Port), CancellationToken.None);
            }
            catch
            {
                await server.DisposeAsync();
                throw;
            }

            return server;

        }

        private Node Station(String Id, IDNSClient? DNSClient = null)
        {
            var station = new Node(Id, DNSClient);
            stations.Add(station);
            return station;
        }

        private WWCPSshClient Client(Node                             Station,
                                     User_Id                          Login,
                                     NetworkingMode?                  NetworkingMode   = null,
                                     NetworkingNode_Id?               ConnectAs        = null,
                                     JObject?                         Hello            = null,
                                     WebSocketClientReconnectPolicy?  Reconnect        = null,
                                     String                           Host             = "127.0.0.1")

            => new (Station,
                    new SshMessageClientOptions {
                        Host             = Host,
                        Port             = port,
                        Ssh              = new SSHClientOptions {
                                               Username       = Login,
                                               VerifyHostKey  = blob => blob.AsSpan().SequenceEqual(hostKey.PublicKeyBlob),
                                               Credentials    = [ stationKey ]
                                           },
                        Subsystem        = WWCPSshServer.WWCPSubsystem,
                        HelloProperties  = Hello,
                        Reconnect        = Reconnect
                    },
                    NetworkingMode,
                    ConnectAs);

        /// <summary>
        /// How long to wait for what is to happen: only a test that fails waits this long, and on a
        /// machine with a dozen test assemblies at work ten seconds were not enough for three connects.
        /// </summary>
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

        private static async Task<T> Within<T>(Task<T> Happening, String What)
        {
            if (await Task.WhenAny(Happening, Task.Delay(Patience)) != Happening)
                Assert.Fail($"{What} did not happen within {Patience.TotalSeconds} s.");
            return await Happening;
        }

        private static async Task Within(Task Happening, String What)
        {
            if (await Task.WhenAny(Happening, Task.Delay(Patience)) != Happening)
                Assert.Fail($"{What} did not happen within {Patience.TotalSeconds} s.");
            await Happening;
        }

        /// <summary>
        /// The server has put a connection of the given networking node on its books - which it does right
        /// after its WELCOME, and so possibly after the client heard it, but before it reads the client's
        /// first message - and routes to that node over itself, which it does a moment later.
        /// </summary>
        private Task<SshMessageConnection> Registered(NetworkingNode_Id NetworkingNodeId, SshMessageConnection? Besides = null)

            => Within(Task.Run(async () => {
                   while (true)
                   {
                       var connection = sshServer!.GetConnectionsFor(NetworkingNodeId).FirstOrDefault(connection => !ReferenceEquals(connection, Besides));
                       if (connection is not null &&
                           sshServer.NetworkingNode.Routing.LookupNetworkingNode(NetworkingNodeId, out var reachability) &&
                           ReferenceEquals(reachability.Server, sshServer))
                           return connection;
                       await Task.Delay(10);
                   }
               }), $"Registering '{NetworkingNodeId}'");

        private static async Task Until(Func<Boolean> Condition, String What)
        {
            var until = DateTimeOffset.UtcNow + Patience;
            while (!Condition())
            {
                if (DateTimeOffset.UtcNow > until)
                    Assert.Fail($"{What} did not happen within {Patience.TotalSeconds} s.");
                await Task.Delay(10);
            }
        }

        #endregion


        #region TheLoginIsTheNetworkingNode()

        /// <summary>
        /// A station is who signed in: registered under its login, routed to over the SSH server from the
        /// moment it was welcomed, and its connection says so in the keys the WebSocket transport uses.
        /// </summary>
        [Test]
        public async Task TheLoginIsTheNetworkingNode()
        {

            var station     = Station("CS001");
            var client      = Client(station, User_Id.Parse("CS001"));

            var connection  = await station.ConnectSshClient(client, NextHopNetworkingNodeId: csmsId);

            var serverSide  = await Registered(cs001);

            Assert.That(sshServer!.Connections,                                  Is.EqualTo(new[] { serverSide }));
            Assert.That(sshServer.ConnectedNetworkingNodeIds,                    Is.EqualTo(new[] { cs001 }));
            Assert.That(serverSide.NetworkingNodeIdOf(),                         Is.EqualTo(cs001));
            Assert.That(serverSide.HasCustomData(WebSocketKeys.ActingNetworkingNodeId), Is.False);
            Assert.That(serverSide.HasCustomData(WebSocketKeys.NetworkingMode),  Is.False, "A standard client says nothing about its networking mode.");

            Assert.That(csms!.Routing.LookupNetworkingNode(cs001, out var toStation), Is.True);
            Assert.That(toStation!.Server,                                       Is.SameAs(sshServer));
            Assert.That(toStation.Transport!.Transport,                          Is.EqualTo(MessageTransport.SSH));
            Assert.That(toStation.WWCPWebSocketServer,                           Is.Null);

            // The client's side: whom it reaches, and that its connection belongs to it.
            Assert.That(connection.NetworkingNodeIdOf(),                         Is.EqualTo(csmsId));
            Assert.That(connection.WWCPClientOf(),                               Is.SameAs(client));
            Assert.That(serverSide.WWCPClientOf(),                               Is.Null);

            Assert.That(station.Routing.LookupNetworkingNode(csmsId, out var toCSMS), Is.True);
            Assert.That(toCSMS!.Client,                                          Is.SameAs(client));
            Assert.That(station.Routing.AllClients,                              Does.Contain(client));
            Assert.That(station.WWCPClients,                                     Does.Contain(client));

        }

        #endregion

        #region MessagesGoBothWays()

        /// <summary>
        /// JSON and binary messages, from the station and to it - each side knowing whom they came from.
        /// </summary>
        [Test]
        public async Task MessagesGoBothWays()
        {

            var atServer  = new ConcurrentQueue<(NetworkingNode_Id Source, Object Message)>();
            var atStation = new ConcurrentQueue<(NetworkingNode_Id Source, Object Message)>();

            sshServer!.OnJSONMessageReceived   += (_, transport, _, _, _, source, json,  _) => { Assert.That(transport, Is.SameAs(sshServer)); atServer.Enqueue((source, json));  return Task.CompletedTask; };
            sshServer. OnBinaryMessageReceived += (_, _,         _, _, _, source, bytes, _) => { atServer.Enqueue((source, bytes)); return Task.CompletedTask; };

            var station   = Station("CS001");
            var client    = Client(station, User_Id.Parse("CS001"));

            client.OnJSONMessageReceived       += (_, transport, _, _, _, source, json,  _) => { Assert.That(transport, Is.SameAs(client));    atStation.Enqueue((source, json));  return Task.CompletedTask; };
            client.OnBinaryMessageReceived     += (_, _,         _, _, _, source, bytes, _) => { atStation.Enqueue((source, bytes)); return Task.CompletedTask; };

            await station.ConnectSshClient(client, NextHopNetworkingNodeId: csmsId);
            await Registered(cs001);

            var boot      = JArray.Parse("""[2,"1","BootNotification",{"reason":"PowerUp"}]""");
            var answer    = JArray.Parse("""[3,"1",{"status":"Accepted"}]""");

            Assert.That((await client.   SendJSONMessage  (boot,          Timestamp.Now, EventTracking_Id.New)).Result, Is.EqualTo(SentMessageResults.Success));
            Assert.That((await client.   SendBinaryMessage([ 1, 2, 3 ],   Timestamp.Now, EventTracking_Id.New)).Result, Is.EqualTo(SentMessageResults.Success));
            Assert.That((await sshServer.SendJSONMessage  (cs001, answer, Timestamp.Now, EventTracking_Id.New)).Result, Is.EqualTo(SentMessageResults.Success));
            Assert.That((await sshServer.SendBinaryMessage(cs001, [ 4, 5 ], Timestamp.Now, EventTracking_Id.New)).Result, Is.EqualTo(SentMessageResults.Success));

            await Until(() => atServer.Count == 2 && atStation.Count == 2, "Two messages each way");

            var serverMessages  = atServer. ToArray();
            var stationMessages = atStation.ToArray();

            Assert.That(serverMessages. Select(message => message.Source), Is.All.EqualTo(cs001));
            Assert.That(stationMessages.Select(message => message.Source), Is.All.EqualTo(csmsId));

            Assert.That(JToken.DeepEquals((JArray) serverMessages. Single(message => message.Message is JArray).Message, boot),   Is.True);
            Assert.That(JToken.DeepEquals((JArray) stationMessages.Single(message => message.Message is JArray).Message, answer), Is.True);
            Assert.That((Byte[]) serverMessages. Single(message => message.Message is Byte[]).Message, Is.EqualTo(new Byte[] { 1, 2, 3 }));
            Assert.That((Byte[]) stationMessages.Single(message => message.Message is Byte[]).Message, Is.EqualTo(new Byte[] { 4, 5 }));

            // Nobody of that name: nothing sent.
            Assert.That((await sshServer.SendJSONMessage(cs002, answer, Timestamp.Now, EventTracking_Id.New)).Result, Is.EqualTo(SentMessageResults.UnknownClient));

        }

        #endregion

        #region ALoginConnectsAsAnotherOnlyWhereAllowed()

        /// <summary>
        /// A local controller's login may connect as one of its stations - naming it in the HELLO - only where
        /// the server allows it to, and then the connection is the station's, and says who opened it.
        /// </summary>
        [Test]
        public async Task ALoginConnectsAsAnotherOnlyWhereAllowed()
        {

            var station  = Station("CS002");

            var refused  = await Assert.ThrowsAsync<SshMessageRefusedException>(() => station.ConnectSshClient(Client(station, User_Id.Parse("CS001"), ConnectAs: cs002)));

            Assert.That(refused!.Code,                       Is.EqualTo(WWCPSshServer.RefusalNotPermitted));
            Assert.That(sshServer!.ConnectedNetworkingNodeIds, Is.Empty);

            sshServer.AllowToActFor(cs001, [ cs002 ]);

            await station.ConnectSshClient(Client(station, User_Id.Parse("CS001"), ConnectAs: cs002));

            var serverSide = await Registered(cs002);

            Assert.That(sshServer.ConnectedNetworkingNodeIds,                                                   Is.EqualTo([ cs002 ]));
            Assert.That(serverSide.NetworkingNodeIdOf(),                                                        Is.EqualTo(cs002));
            Assert.That(serverSide.TryGetCustomDataAs<NetworkingNode_Id>(WebSocketKeys.ActingNetworkingNodeId), Is.EqualTo(cs001));

            // Naming itself is no acting for anybody.
            var other = Station("CS001");

            await other.ConnectSshClient(Client(other, User_Id.Parse("CS001"), ConnectAs: cs001));

            Assert.That((await Registered(cs001)).HasCustomData(WebSocketKeys.ActingNetworkingNodeId), Is.False);

            // Allowed no more: refused again - and the open connection stays.
            sshServer.DisallowToActFor(cs001, [ cs002 ]);

            var refusedAgain = await Assert.ThrowsAsync<SshMessageRefusedException>(() => station.ConnectSshClient(Client(station, User_Id.Parse("CS001"), ConnectAs: cs002)));

            Assert.That(refusedAgain!.Code,                       Is.EqualTo(WWCPSshServer.RefusalNotPermitted));
            Assert.That(sshServer.GetConnectionsFor(cs002).Single(), Is.SameAs(serverSide));

        }

        #endregion

        #region ASecondConnection_IsRefused_WhileTheFirstAnswers()

        /// <summary>
        /// By default, a station that connects again while its older connection still answers the probe is
        /// refused as "connection-exists", with a time to try again after - and the older one stays the
        /// station's (white paper "EVQI Transport", chapter 12).
        /// </summary>
        [Test]
        public async Task ASecondConnection_IsRefused_WhileTheFirstAnswers()
        {

            var station  = Station("CS001");
            var older    = Client(station, User_Id.Parse("CS001"));
            var newer    = Client(station, User_Id.Parse("CS001"));

            await station.ConnectSshClient(older, NextHopNetworkingNodeId: csmsId);

            var olderServerSide = await Registered(cs001);

            var refused = await Assert.ThrowsAsync<SshMessageRefusedException>(() => station.ConnectSshClient(newer, NextHopNetworkingNodeId: csmsId));

            Assert.That(refused!.Code,                        Is.EqualTo(SshMessageRefusal.ConnectionExists));
            Assert.That(refused.RetryAfter,                   Is.InRange(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60)));
            Assert.That(olderServerSide.IsAlive,              Is.True);
            Assert.That(sshServer!.GetConnectionsFor(cs001),  Is.EqualTo(new[] { olderServerSide }));

        }

        #endregion

        #region AStationKeptOutAtItsFirstConnect_IsToldOfEveryRefusal_InARow()

        /// <summary>
        /// A station refused as "connection-exists" at its first connect keeps trying by itself, and says of
        /// every refusal how many there were in a row and when it tries again - no sooner than the server
        /// said (white paper "EVQI Transport", section 12.6). Once the older connection is gone, it gets in,
        /// and the count starts again.
        /// </summary>
        [Test]
        public async Task AStationKeptOutAtItsFirstConnect_IsToldOfEveryRefusal_InARow()
        {

            sshServer    = csms!.AttachSshServer(new WWCPSshServer(csms, new SshMessageServerOptions {
                                                                             Subsystem            = WWCPSshServer.WWCPSubsystem,
                                                                             ProbeTimeout         = TimeSpan.FromSeconds(1),
                                                                             DuplicateRetryAfter  = TimeSpan.FromSeconds(1)
                                                                         }));

            var station  = Station("CS001");
            var older    = Client(station, User_Id.Parse("CS001"));
            var newer    = Client(station, User_Id.Parse("CS001"), Reconnect: new WebSocketClientReconnectPolicy(InitialDelay: TimeSpan.FromMilliseconds(100), MaxDelay: TimeSpan.FromMilliseconds(200)));

            var told     = new ConcurrentQueue<(WebSocketDuplicateSignal Signal, UInt32 RefusalsInARow, TimeSpan? Next)>();
            newer.OnDuplicateSignal += (_, _, signal, refusalsInARow, next, _) => { told.Enqueue((signal, refusalsInARow, next)); return Task.CompletedTask; };

            var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            newer.OnConnected += (_, _, _, _, _, _, _) => { connected.TrySetResult(); return Task.CompletedTask; };

            await station.ConnectSshClient(older, NextHopNetworkingNodeId: csmsId);

            var olderServerSide = await Registered(cs001);

            Assert.That(async () => await station.ConnectSshClient(newer, NextHopNetworkingNodeId: csmsId), Throws.InstanceOf<SshMessageRefusedException>());

            await Until(() => told.Count >= 3, "Three refusals told");

            var refusals = told.ToArray();

            Assert.Multiple(() => {
                Assert.That(refusals.Select(one => one.Signal),          Is.All.EqualTo(WebSocketDuplicateSignal.Refused));
                Assert.That(refusals.Select(one => one.RefusalsInARow),  Is.EqualTo(Enumerable.Range(1, refusals.Length).Select(n => (UInt32) n)));
                Assert.That(refusals.Select(one => one.Next),            Is.All.GreaterThanOrEqualTo(TimeSpan.FromSeconds(1)), "Sooner than the server said.");
                Assert.That(olderServerSide.IsAlive,                     Is.True);
            });

            await older.Close();

            await Within(connected.Task, "The newer connection, once the older is gone");

            Assert.That(newer.MessageClient.DuplicateRefusalsInARow, Is.Zero);

        }

        #endregion

        #region AStationActingForItself_AndALocalControllerForIt_AreServedSideBySide()

        /// <summary>
        /// A station connected directly and through a local controller at once is two identities - its own
        /// login as itself, and the controller's as it - so both connections are served with the default
        /// policy, and on the books; the end of one leaves the other (white paper "EVQI Transport", R6).
        /// </summary>
        [Test]
        public async Task AStationActingForItself_AndALocalControllerForIt_AreServedSideBySide()
        {

            sshServer!.AllowToActFor(cs002, [ cs001 ]);

            var station     = Station("CS001");
            var controller  = Station("CS002");
            var direct      = Client(station,    User_Id.Parse("CS001"));
            var through     = Client(controller, User_Id.Parse("CS002"), ConnectAs: cs001);

            await station.   ConnectSshClient(direct,  NextHopNetworkingNodeId: csmsId);
            var directServerSide   = await Registered(cs001);

            await controller.ConnectSshClient(through, NextHopNetworkingNodeId: csmsId);
            var throughServerSide  = await Registered(cs001, Besides: directServerSide);

            Assert.That(sshServer.GetConnectionsFor(cs001), Is.EquivalentTo(new[] { directServerSide, throughServerSide }));

            await direct.Close();

            await Until(() => !sshServer.Connections.Contains(directServerSide), "The direct connection's end at the server");

            Assert.That(sshServer.GetConnectionsFor(cs001), Is.EqualTo(new[] { throughServerSide }));

        }

        #endregion

        #region ALocalController_ConnectsSeveralStations_UnderItsOneLogin()

        /// <summary>
        /// A local controller connects each of its stations under its one login - one identity per station -
        /// and all of them are served. A second connection of the controller as a station it is connected as
        /// already is the same identity again, and refused while the first answers.
        /// </summary>
        [Test]
        public async Task ALocalController_ConnectsSeveralStations_UnderItsOneLogin()
        {

            var cs003 = NetworkingNode_Id.Parse("CS003");

            sshServer!.AllowToActFor(cs001, [ cs002, cs003 ]);

            var controller  = Station("CS001");

            await controller.ConnectSshClient(Client(controller, User_Id.Parse("CS001"), ConnectAs: cs002), NextHopNetworkingNodeId: csmsId);
            var asCS002 = await Registered(cs002);

            await controller.ConnectSshClient(Client(controller, User_Id.Parse("CS001"), ConnectAs: cs003), NextHopNetworkingNodeId: csmsId);
            var asCS003 = await Registered(cs003);

            Assert.That(sshServer.ConnectedNetworkingNodeIds, Is.EquivalentTo(new[] { cs002, cs003 }));

            var refused = await Assert.ThrowsAsync<SshMessageRefusedException>(() => controller.ConnectSshClient(Client(controller, User_Id.Parse("CS001"), ConnectAs: cs002), NextHopNetworkingNodeId: csmsId));

            Assert.That(refused!.Code,                       Is.EqualTo(SshMessageRefusal.ConnectionExists));
            Assert.That(sshServer.GetConnectionsFor(cs002),  Is.EqualTo(new[] { asCS002 }));
            Assert.That(sshServer.GetConnectionsFor(cs003),  Is.EqualTo(new[] { asCS003 }));

        }

        #endregion

        #region WithParallel_TwoConnectionsOfOneIdentity_AreServedSideBySide()

        /// <summary>
        /// Where the server's policy is Parallel, a station that connects twice under its own login has both
        /// connections on the books - and the end of one leaves the other.
        /// </summary>
        [Test]
        public async Task WithParallel_TwoConnectionsOfOneIdentity_AreServedSideBySide()
        {

            sshServer   = csms!.AttachSshServer(new WWCPSshServer(csms, DuplicatePolicy: SshDuplicatePolicy.Parallel));

            var station = Station("CS001");
            var first   = Client(station, User_Id.Parse("CS001"));
            var second  = Client(station, User_Id.Parse("CS001"));

            await station.ConnectSshClient(first,  NextHopNetworkingNodeId: csmsId);
            var firstServerSide   = await Registered(cs001);

            await station.ConnectSshClient(second, NextHopNetworkingNodeId: csmsId);
            var secondServerSide  = await Registered(cs001, Besides: firstServerSide);

            Assert.That(sshServer.GetConnectionsFor(cs001), Is.EquivalentTo(new[] { firstServerSide, secondServerSide }));

            await first.Close();

            await Until(() => !sshServer.Connections.Contains(firstServerSide), "The first connection's end at the server");

            Assert.That(sshServer.GetConnectionsFor(cs001), Is.EqualTo(new[] { secondServerSide }));

        }

        #endregion

        #region WithReplace_TheNewestConnectionIsTheOne()

        /// <summary>
        /// Where the server's policy is Replace, a station that connects again replaces its older connection,
        /// which is closed as superseded (4000) - and whose end, when it comes, does not take the newer one
        /// off the books.
        /// </summary>
        [Test]
        public async Task WithReplace_TheNewestConnectionIsTheOne()
        {

            sshServer    = csms!.AttachSshServer(new WWCPSshServer(csms, DuplicatePolicy: SshDuplicatePolicy.Replace));

            var station  = Station("CS001");
            var older    = Client(station, User_Id.Parse("CS001"));
            var newer    = Client(station, User_Id.Parse("CS001"));

            var olderClosed = new TaskCompletionSource<SshMessageCloseInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
            older.OnConnectionClosed += (_, _, _, _, close, _) => { olderClosed.TrySetResult(close); return Task.CompletedTask; };

            await station.ConnectSshClient(older, NextHopNetworkingNodeId: csmsId);

            var olderServerSide = await Registered(cs001);

            await station.ConnectSshClient(newer, NextHopNetworkingNodeId: csmsId);

            var newerServerSide = await Registered(cs001, Besides: olderServerSide);

            var close = await Within(olderClosed.Task, "The older connection's end");

            Assert.That(close.Code,   Is.EqualTo(MessageCloseCode.Superseded));
            Assert.That(close.ByPeer, Is.True);

            // Its end has reached the server by the time it has no connection under it any more.
            await Until(() => !sshServer!.Connections.Contains(olderServerSide), "The older connection's end at the server");

            Assert.That(sshServer!.GetConnectionsFor(cs001),  Is.EqualTo(new[] { newerServerSide }));
            Assert.That(sshServer.ConnectedNetworkingNodeIds, Is.EqualTo(new[] { cs001 }));

            // And the newer one going leaves nobody.
            await newer.Close();

            await Until(() => !sshServer.ConnectedNetworkingNodeIds.Any(), "The newer connection's end at the server");

            Assert.That(sshServer.GetConnectionsFor(cs001), Is.Empty);

        }

        #endregion

        #region WithReplace_TheOlderIsToldItWasSuperseded_AndStaysAway()

        /// <summary>
        /// The older connection, closed with 4000, is told so - and stays away for its SupersededBackOff
        /// rather than taking the newer one's place at once.
        /// </summary>
        [Test]
        public async Task WithReplace_TheOlderIsToldItWasSuperseded_AndStaysAway()
        {

            sshServer    = csms!.AttachSshServer(new WWCPSshServer(csms, DuplicatePolicy: SshDuplicatePolicy.Replace));

            var station  = Station("CS001");
            var older    = Client(station, User_Id.Parse("CS001"), Reconnect: new WebSocketClientReconnectPolicy(InitialDelay:       TimeSpan.FromMilliseconds(100),
                                                                                                                 MaxDelay:           TimeSpan.FromMilliseconds(200),
                                                                                                                 SupersededBackOff:  TimeSpan.FromSeconds(30)));
            var newer    = Client(station, User_Id.Parse("CS001"));

            var told     = new TaskCompletionSource<(WebSocketDuplicateSignal Signal, TimeSpan? Next)>(TaskCreationOptions.RunContinuationsAsynchronously);
            older.OnDuplicateSignal += (_, _, signal, _, next, _) => { told.TrySetResult((signal, next)); return Task.CompletedTask; };

            await station.ConnectSshClient(older, NextHopNetworkingNodeId: csmsId);

            var olderServerSide = await Registered(cs001);

            await station.ConnectSshClient(newer, NextHopNetworkingNodeId: csmsId);

            var newerServerSide = await Registered(cs001, Besides: olderServerSide);

            var (signal, next) = await Within(told.Task, "The older client hearing that it was superseded");

            // Back within a fifth of a second, it would have taken the newer one's place by now.
            await Task.Delay(TimeSpan.FromSeconds(1));

            Assert.Multiple(() => {
                Assert.That(signal,                                Is.EqualTo(WebSocketDuplicateSignal.Superseded));
                Assert.That(next,                                  Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(30)));
                Assert.That(newerServerSide.IsAlive,               Is.True);
                Assert.That(sshServer!.GetConnectionsFor(cs001),   Is.EqualTo(new[] { newerServerSide }));
            });

        }

        #endregion

        #region TheNetworkingModeIsTold()

        /// <summary>
        /// An overlay network client says so in its HELLO; a mode that is no mode's name is refused.
        /// </summary>
        [Test]
        public async Task TheNetworkingModeIsTold()
        {

            var station = Station("CS001");

            await station.ConnectSshClient(Client(station, User_Id.Parse("CS001"), NetworkingMode.OverlayNetwork));

            Assert.That((await Registered(cs001)).TryGetCustomDataAs<NetworkingMode>(WebSocketKeys.NetworkingMode), Is.EqualTo(NetworkingMode.OverlayNetwork));

            foreach (var notAMode in new JToken[] { "2", "overlaynetwork", "Standard, OverlayNetwork", 1, JValue.CreateNull() })
            {

                var refused = await Assert.ThrowsAsync<SshMessageRefusedException>(() => Client(station, User_Id.Parse("CS002"), Hello: new JObject(new JProperty(WWCPSshServer.HelloNetworkingMode, notAMode))).Connect(),
                                                                             $"networkingMode {notAMode.ToString(Newtonsoft.Json.Formatting.None)}");

                Assert.That(refused!.Code, Is.EqualTo(SshMessageRefusal.InvalidHello), $"networkingMode {notAMode.ToString(Newtonsoft.Json.Formatting.None)}");

            }

            var badId = await Assert.ThrowsAsync<SshMessageRefusedException>(() => Client(station, User_Id.Parse("CS002"), Hello: new JObject(new JProperty(WWCPSshServer.HelloNetworkingNodeId, 42))).Connect());

            Assert.That(badId!.Code, Is.EqualTo(SshMessageRefusal.InvalidHello));

        }

        #endregion

        #region ANodeBehindAnother_IsReachedOnlyInTheOverlayNetwork(Mode)

        /// <summary>
        /// A message for a station behind a local controller goes over the controller's connection only where
        /// the controller said in its HELLO that it is in the overlay network. Over a standard connection it
        /// would name no destination, and the controller would take it as its own: nothing is sent, as to a
        /// node nobody knows. What is for the controller itself goes either way.
        /// </summary>
        [TestCase(null,                           false, TestName = "ANodeBehindAStandardConnection_IsNotReached")]
        [TestCase(NetworkingMode.OverlayNetwork,  true,  TestName = "ANodeBehindAnOverlayConnection_IsReached")]
        public async Task ANodeBehindAnother_IsReachedOnlyInTheOverlayNetwork(NetworkingMode?  Mode,
                                                                             Boolean          Reached)
        {

            var lc001       = NetworkingNode_Id.Parse("LC001");
            var atLC        = new ConcurrentQueue<JArray>();

            var controller  = Station("LC001");
            var client      = Client(controller, User_Id.Parse("LC001"), Mode);

            client.OnJSONMessageReceived += (_, _, _, _, _, _, json, _) => { atLC.Enqueue(json); return Task.CompletedTask; };

            await controller.ConnectSshClient(client, NextHopNetworkingNodeId: csmsId);

            var serverSide  = await Registered(lc001);

            csms!.Routing.AddOrUpdateStaticRouting(cs002, lc001);

            var reset       = JArray.Parse("""[2,"CS002","csms","1","Reset",{"type":"Immediate"}]""");
            var toStation   = await sshServer!.SendJSONMessage(cs002, reset, Timestamp.Now, EventTracking_Id.New);

            Assert.Multiple(() => {
                Assert.That(sshServer.GetConnectionsFor(lc001),   Is.EqualTo(new[] { serverSide }), "the controller itself is not reached");
                Assert.That(sshServer.GetConnectionsFor(cs002),   Reached ? Is.EqualTo(new[] { serverSide }) : Is.Empty);
                Assert.That(toStation.Result,                     Is.EqualTo(Reached ? SentMessageResults.Success : SentMessageResults.UnknownClient));
            });

            if (Reached)
                await Until(() => atLC.Count == 1, "The message for the station at the controller");
            else
            {
                await Task.Delay(TimeSpan.FromMilliseconds(300));
                Assert.That(atLC, Is.Empty, "the controller got a message for the station behind it over its standard connection");
            }

        }

        #endregion

        #region AFirstConnectThatFailsIsTriedAgain()

        /// <summary>
        /// A station that starts while its CSMS is down reaches it once it is up, where it has a reconnect
        /// policy - as a WebSocket client does.
        /// </summary>
        [Test]
        public async Task AFirstConnectThatFailsIsTriedAgain()
        {

            await listener!.DisposeAsync();
            listener = null;

            var station   = Station("CS001");
            var client    = Client(station, User_Id.Parse("CS001"), Reconnect: new WebSocketClientReconnectPolicy(InitialDelay: TimeSpan.FromMilliseconds(100), MaxDelay: TimeSpan.FromMilliseconds(200)));

            var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            client.OnConnected += (_, _, _, _, _, _, _) => { connected.TrySetResult(); return Task.CompletedTask; };

            Assert.That(async () => await station.ConnectSshClient(client, NextHopNetworkingNodeId: csmsId), Throws.Exception);

            listener = await Listen(port);

            await Within(connected.Task, "The connection once the CSMS is up");
            await Registered(cs001);

            Assert.That(sshServer!.ConnectedNetworkingNodeIds, Is.EqualTo(new[] { cs001 }));
            Assert.That(client.Connection!.NetworkingNodeIdOf(), Is.EqualTo(csmsId), "Every connection the client makes is written down.");

        }

        #endregion

        #region WhoeverHearsOfAConnection_FindsWhomItReaches(FirstAttemptFails)

        /// <summary>
        /// Whoever hears of a connection - subscribed to the client before the node keeps it up - is told
        /// whom it reaches, finds that written on it, and finds the route through it: on the first
        /// connection, and on one the client made by itself after a first attempt that failed. Written down
        /// in a handler of OnConnected of its own, the node did so after such a handler had heard of it -
        /// and AFirstConnectThatFailsIsTriedAgain, waiting for that handler, found no id on a busy machine.
        /// </summary>
        [TestCase(false)]
        [TestCase(true)]
        public async Task WhoeverHearsOfAConnection_FindsWhomItReaches(Boolean FirstAttemptFails)
        {

            if (FirstAttemptFails)
            {
                await listener!.DisposeAsync();
                listener = null;
            }

            var station   = Station("CS001");
            var client    = Client(station, User_Id.Parse("CS001"), Reconnect: new WebSocketClientReconnectPolicy(InitialDelay: TimeSpan.FromMilliseconds(100), MaxDelay: TimeSpan.FromMilliseconds(200)));

            NetworkingNode_Id?  told     = null;
            NetworkingNode_Id?  written  = null;
            var                 routed   = false;

            var heard = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            client.OnConnected += (_, _, connection, networkingNodeId, _, _, _) => {

                told     = networkingNodeId;
                written  = connection.NetworkingNodeIdOf();
                routed   = station.Routing.LookupNetworkingNode(csmsId, out var toCSMS) && ReferenceEquals(toCSMS!.Client, client);

                heard.TrySetResult();
                return Task.CompletedTask;

            };

            if (FirstAttemptFails)
            {
                Assert.That(async () => await station.ConnectSshClient(client, NextHopNetworkingNodeId: csmsId), Throws.Exception);
                listener = await Listen(port);
            }
            else
                await station.ConnectSshClient(client, NextHopNetworkingNodeId: csmsId);

            await Within(heard.Task, "Hearing of the connection");

            Assert.That(told,    Is.EqualTo(csmsId), "Told whom the connection reaches.");
            Assert.That(written, Is.EqualTo(csmsId), "Found it written on the connection.");
            Assert.That(routed,  Is.True,            "Found the route through it.");

        }

        #endregion

        #region AFirstConnectThatFailsSaysSoEveryTime()

        /// <summary>
        /// Every attempt a client makes by itself before its first connection that fails is said, with when
        /// the next one is - where nobody heard of them, and a login the CSMS turned away went on being tried.
        /// </summary>
        [Test]
        public async Task AFirstConnectThatFailsSaysSoEveryTime()
        {

            await listener!.DisposeAsync();
            listener = null;

            var station  = Station("CS001");
            var client   = Client(station, User_Id.Parse("CS001"), Reconnect: new WebSocketClientReconnectPolicy(InitialDelay: TimeSpan.FromMilliseconds(100), MaxDelay: TimeSpan.FromMilliseconds(200)));

            var failed   = new ConcurrentQueue<(UInt32 Attempt, TimeSpan? Next)>();
            client.OnConnectFailed += (_, _, _, attempt, next, _) => { failed.Enqueue((attempt, next)); return Task.CompletedTask; };

            Assert.That(async () => await station.ConnectSshClient(client, NextHopNetworkingNodeId: csmsId), Throws.Exception);

            await Until(() => failed.Count >= 2, "Two attempts by itself said");

            await client.Close();

            Assert.Multiple(() => {
                Assert.That(failed.Select(one => one.Attempt).Take(2), Is.EqualTo(new UInt32[] { 1, 2 }));
                Assert.That(failed.All(one => one.Next.HasValue), Is.True, "An attempt that is followed by another said none comes.");
            });

        }

        #endregion

        #region AHostNameIsResolvedWithTheNodesDNSClient()

        /// <summary>
        /// A host name is resolved with the DNS client of the node that connects - not with the resolver of
        /// the operating system, which does not know the name at all.
        /// </summary>
        [Test]
        public async Task AHostNameIsResolvedWithTheNodesDNSClient()
        {

            var dns      = new LoopbackDNS();
            var station  = Station("CS001", dns);

            // .test is a name no resolver of an operating system answers, and one a name resolution library
            // hands to its DNS client as any other (RFC 6761 §6.2) - unlike .invalid, which it answers itself
            // with "no such name" and asks no DNS client for (§6.4).
            var client   = Client(station, User_Id.Parse("CS001"), Host: "csms.test");

            await station.ConnectSshClient(client, NextHopNetworkingNodeId: csmsId);
            await Registered(cs001);

            Assert.That(dns.Asked, Is.GreaterThan(0), "The node's DNS client was not asked.");

        }

        #endregion

        #region ADisconnectedClientIsNoLongerTheStations()

        /// <summary>
        /// A station that lets go of its SSH client with DisconnectClient forgets it: it is no longer among
        /// its clients nor a route, and it connects no more although it was told to come back.
        /// </summary>
        [Test]
        public async Task ADisconnectedClientIsNoLongerTheStations()
        {

            var station = Station("CS001");
            var client  = Client(station, User_Id.Parse("CS001"), Reconnect: new WebSocketClientReconnectPolicy(InitialDelay: TimeSpan.FromMilliseconds(100)));

            await station.ConnectSshClient(client, NextHopNetworkingNodeId: csmsId);
            await Registered(cs001);

            Assert.That(station.WWCPSshClients, Does.Contain(client));

            var wasOne  = await station.DisconnectClient(client, "Connecting to another one.");

            Assert.That(client.IsConnected, Is.False);

            await Task.Delay(400);

            Assert.Multiple(() => {
                Assert.That(wasOne,                                                 Is.True);
                Assert.That(station.WWCPSshClients,                                 Does.Not.Contain(client));
                Assert.That(station.WWCPClients,                                    Does.Not.Contain(client));
                Assert.That(station.Routing.LookupNetworkingNode(csmsId, out _),    Is.False,
                            "The route through the client let go of was still there.");
                Assert.That(sshServer!.ConnectedNetworkingNodeIds,                  Is.Empty,
                            "The client the station let go of connected again.");
            });

        }

        #endregion

        #region StoppingTheNodesEndsTheirConnections()

        /// <summary>
        /// A CSMS that stops tells its stations it is going away; a station that stops ends its connection
        /// and connects no more.
        /// </summary>
        [Test]
        public async Task StoppingTheNodesEndsTheirConnections()
        {

            var station = Station("CS001");
            var client  = Client(station, User_Id.Parse("CS001"), Reconnect: new WebSocketClientReconnectPolicy(InitialDelay: TimeSpan.FromMilliseconds(100)));

            var closed  = new TaskCompletionSource<SshMessageCloseInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
            client.OnConnectionClosed += (_, _, _, _, close, _) => { closed.TrySetResult(close); return Task.CompletedTask; };

            await station.ConnectSshClient(client, NextHopNetworkingNodeId: csmsId);
            await Registered(cs001);

            await csms!.Stop();

            var close = await Within(closed.Task, "The station hearing the CSMS go");

            Assert.That(close.Code, Is.EqualTo(MessageCloseCode.GoingAway));

            // It comes back: the subsystem is served for as long as the SSH server serves it.
            await Until(() => client.IsConnected, "The station's reconnect");

            await station.Stop();

            Assert.That(client.IsConnected, Is.False);

            await Task.Delay(400);

            Assert.That(sshServer!.ConnectedNetworkingNodeIds, Is.Empty, "A stopped station connects no more.");

        }

        #endregion

    }

}
