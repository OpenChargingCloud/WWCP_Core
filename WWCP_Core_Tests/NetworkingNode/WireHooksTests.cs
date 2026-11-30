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
using cloud.charging.open.protocols.WWCP.UnitTests.WebSockets;

#endregion

namespace cloud.charging.open.protocols.WWCP.UnitTests.NetworkingNode
{

    /// <summary>
    /// A kind of node is told of every client and SSH server of its own as it
    /// is attached or connects - a WebSocket client before it connects, so
    /// that what the far end says at once is heard.
    /// </summary>
    [TestFixture]
    public class WireHooksTests
    {

        #region (class) Node

        private sealed class Node : AWWCPNetworkingNode
        {

            public readonly List<String> Wired    = [];
            public readonly List<String> Unwired  = [];

            public Node()
                : base(NetworkingNode_Id.Parse("wiring"))
            { }

            protected override void WireWebSocketClient(IWWCPWebSocketClient WebSocketClient)
            {
                base.WireWebSocketClient(WebSocketClient);
                Wired.Add($"websocket client, {((WebSocketClient as WWCPWebSocketClient)?.WebSocketClientConnection is null ? "not connected yet" : "connected")}");
            }

            protected override void WireSshClient(WWCPSshClient SshClient)
            {
                base.WireSshClient(SshClient);
                Wired.Add("ssh client");
            }

            protected override void WireSshServer(WWCPSshServer SshServer)
            {
                base.WireSshServer(SshServer);
                Wired.Add("ssh server");
            }

            public WWCPWebSocketServer AttachWebSocketServer()
            {
                var webSocketServer = new WWCPWebSocketServer(this, RequireAuthentication: false);
                WireWebSocketServer(webSocketServer);
                return webSocketServer;
            }

            protected override void UnwireWebSocketServer(IWWCPWebSocketServer WebSocketServer)
            {
                base.UnwireWebSocketServer(WebSocketServer);
                Unwired.Add("websocket server");
            }

            protected override void UnwireWebSocketClient(IWWCPWebSocketClient WebSocketClient)
            {
                base.UnwireWebSocketClient(WebSocketClient);
                Unwired.Add("websocket client");
            }

            protected override void UnwireSshClient(WWCPSshClient SshClient)
            {
                base.UnwireSshClient(SshClient);
                Unwired.Add("ssh client");
            }

            protected override void UnwireSshServer(WWCPSshServer SshServer)
            {
                base.UnwireSshServer(SshServer);
                Unwired.Add("ssh server");
            }

        }

        #endregion


        #region AWebSocketClient_IsWired_BeforeItConnects()

        [Test]
        public async Task AWebSocketClient_IsWired_BeforeItConnects()
        {

            var node    = new Node();
            var server  = await TestPorts.Start(freePort => new WebSocketServer(HTTPPort:               freePort,
                                                                                RequireAuthentication:  false));

            try
            {

                var client = new WWCPWebSocketClient(node,
                                                     URL.Parse($"ws://127.0.0.1:{server.IPPort}"),
                                                     DisableWebSocketPings: true);

                var response = await node.ConnectWebSocketClient(client, NetworkingNode_Id.Parse("back-end"));

                Assert.That(response.HTTPStatusCode.Code, Is.EqualTo(101));
                Assert.That(node.Wired, Is.EqualTo(new[] { "websocket client, not connected yet" }));

                await client.Close();

            }
            finally
            {
                await server.Shutdown();
            }

        }

        #endregion

        #region AnSshServer_IsWired_AsItIsAttached()

        [Test]
        public void AnSshServer_IsWired_AsItIsAttached()
        {

            var node = new Node();

            node.AttachSshServer(new WWCPSshServer(node));

            Assert.That(node.Wired, Is.EqualTo(new[] { "ssh server" }));

        }

        #endregion


        #region AnSshServer_IsUnwired_AsItIsDetached()

        /// <summary>
        /// A server taken from a node is unwired from it - a server handed on to
        /// another node is otherwise still heard, and answered, by the first.
        /// </summary>
        [Test]
        public void AnSshServer_IsUnwired_AsItIsDetached()
        {

            var node       = new Node();
            var sshServer  = node.AttachSshServer(new WWCPSshServer(node));

            Assert.That(node.DetachSshServer(sshServer),  Is.True);
            Assert.That(node.Unwired,                     Is.EqualTo(new[] { "ssh server" }));
            Assert.That(node.WWCPSshServers,              Is.Empty);

            // Not one of its servers any more: nothing to unwire.
            Assert.That(node.DetachSshServer(sshServer),  Is.False);
            Assert.That(node.Unwired,                     Is.EqualTo(new[] { "ssh server" }));

        }

        #endregion

        #region AWebSocketServer_IsUnwired_AsItIsDetached()

        [Test]
        public void AWebSocketServer_IsUnwired_AsItIsDetached()
        {

            var node             = new Node();
            var webSocketServer  = node.AttachWebSocketServer();

            Assert.That(node.DetachWebSocketServer(webSocketServer),  Is.True);
            Assert.That(node.Unwired,                                 Is.EqualTo(new[] { "websocket server" }));
            Assert.That(node.WWCPWebSocketServers,                    Is.Empty);

            Assert.That(node.DetachWebSocketServer(webSocketServer),  Is.False);
            Assert.That(node.Unwired,                                 Is.EqualTo(new[] { "websocket server" }));

        }

        #endregion

        #region AWebSocketClient_IsUnwired_AsItIsDisconnected()

        [Test]
        public async Task AWebSocketClient_IsUnwired_AsItIsDisconnected()
        {

            var node    = new Node();
            var server  = await TestPorts.Start(freePort => new WebSocketServer(HTTPPort:               freePort,
                                                                                RequireAuthentication:  false));

            try
            {

                var client = new WWCPWebSocketClient(node,
                                                     URL.Parse($"ws://127.0.0.1:{server.IPPort}"),
                                                     DisableWebSocketPings: true);

                await node.ConnectWebSocketClient(client, NetworkingNode_Id.Parse("back-end"));

                Assert.That(await node.DisconnectClient(client),  Is.True);
                Assert.That(node.Unwired,                          Is.EqualTo(new[] { "websocket client" }));

                // One that is not the node's is closed all the same, and not unwired.
                Assert.That(await node.DisconnectClient(client),  Is.False);
                Assert.That(node.Unwired,                          Is.EqualTo(new[] { "websocket client" }));

            }
            finally
            {
                await server.Shutdown();
            }

        }

        #endregion

    }

}
