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

using cloud.charging.open.protocols.WWCP.NetworkingNode;

#endregion

namespace cloud.charging.open.protocols.WWCP.UnitTests.NetworkingNode
{

    /// <summary>
    /// Several routes through networking hubs to one destination: which one is
    /// taken, and which ones are left when some are taken away.
    /// </summary>
    /// <remarks>
    /// Taking away the routes through one hub took away those through the others,
    /// and kept its own of another priority. And where no route of a priority had
    /// any weight, looking for one threw an exception.
    /// </remarks>
    [TestFixture]
    public class RoutesThroughHubsTests
    {

        #region (class) Node

        private sealed class Node : AWWCPNetworkingNode
        {
            public Node()
                : base(NetworkingNode_Id.Parse("routing"),
                       DisableSendHeartbeats:    true,
                       DisableMaintenanceTasks:  true)
            { }
        }

        #endregion

        #region Data

        private static readonly NetworkingNode_Id  Station  = NetworkingNode_Id.Parse("station");
        private static readonly NetworkingNode_Id  A        = NetworkingNode_Id.Parse("hub-a");
        private static readonly NetworkingNode_Id  B        = NetworkingNode_Id.Parse("hub-b");

        #endregion

        #region (private) Hubs(Routing)

        /// <summary>
        /// The hubs 200 messages to the station would go through.
        /// </summary>
        private static NetworkingNode_Id?[] Hubs(Routing Routing)

            => [.. Enumerable.Range(0, 200).
                              Select(_ => Routing.LookupNetworkingNode(Station, out var route)
                                              ? route.NetworkingHub
                                              : null).
                              Distinct() ];

        #endregion


        #region TheRoutesThroughOneHub_AreTakenAway(Priority, Left)

        /// <summary>
        /// Hub A at the priorities 0 and 1, hub B at 2: without A at 0 there is A at 1, and without
        /// any A there is B.
        /// </summary>
        [TestCase((Byte) 0,  "hub-a")]
        [TestCase((Byte) 7,  "hub-a")]
        [TestCase(null,      "hub-b")]
        public void TheRoutesThroughOneHub_AreTakenAway(Byte? Priority, String Left)
        {

            var routing = new Node().Routing;
            routing.AddOrUpdateStaticRouting(Station, A, 0);
            routing.AddOrUpdateStaticRouting(Station, A, 1);
            routing.AddOrUpdateStaticRouting(Station, B, 2);

            routing.RemoveStaticRouting(Station, A, Priority);

            Assert.That(Hubs(routing),                                    Is.EqualTo(new NetworkingNode_Id?[] { NetworkingNode_Id.Parse(Left) }));
            Assert.That(routing.GetNetworkRoutingInformation().Count(),   Is.EqualTo(Priority switch { 0 => 2, 7 => 3, _ => 1 }));

        }

        #endregion

        #region ARouteThatIsKnown_IsReplaced()

        /// <summary>
        /// The same hub at the same priority is one route, however often it is given: with the
        /// weight it was given last, and beside the routes through other hubs.
        /// </summary>
        [Test]
        public void ARouteThatIsKnown_IsReplaced()
        {

            var routing = new Node().Routing;
            routing.AddOrUpdateStaticRouting(Station, A, 1, 1);
            routing.AddOrUpdateStaticRouting(Station, B, 1, 1);
            routing.AddOrUpdateStaticRouting(Station, A, 1, 7);

            Assert.That(routing.GetNetworkRoutingInformation().Select(route => route.Weight),  Is.EquivalentTo(new Byte[] { 1, 7 }));
            Assert.That(Hubs(routing),                                                         Is.EquivalentTo(new NetworkingNode_Id?[] { A, B }));

        }

        #endregion

        #region LookingForARoute_WhileTheyChange()

        /// <summary>
        /// Routes may change at any time: whoever is looking for one meanwhile finds one.
        /// </summary>
        [Test]
        public async Task LookingForARoute_WhileTheyChange()
        {

            var routing  = new Node().Routing;
            routing.AddOrUpdateStaticRouting(Station, A, 1);

            using var stop    = new CancellationTokenSource();

            var changing = Task.Run(() => {
                               for (var round = 0; !stop.IsCancellationRequested; round++)
                                   routing.AddOrUpdateStaticRouting(Station, NetworkingNode_Id.Parse($"hub-{round % 50}"), 1);
                           });

            try
            {
                for (var i = 0; i < 20000; i++)
                    Assert.That(routing.LookupNetworkingNode(Station, out _), Is.True);
            }
            finally
            {
                await stop.CancelAsync();
                await changing;
            }

        }

        #endregion

        #region TheLastRoute_IsTakenAway()

        [Test]
        public void TheLastRoute_IsTakenAway()
        {

            var routing = new Node().Routing;
            routing.AddOrUpdateStaticRouting(Station, A);
            routing.RemoveStaticRouting     (Station, A);

            Assert.That(routing.LookupNetworkingNode(Station, out _), Is.False);

        }

        #endregion

        #region WithoutAnyWeight_BothAreTaken()

        /// <summary>
        /// That one of them is not taken once in 200 times happens once in 2^199.
        /// </summary>
        [Test]
        public void WithoutAnyWeight_BothAreTaken()
        {

            var routing = new Node().Routing;
            routing.AddOrUpdateStaticRouting(Station, A, 0, 0);
            routing.AddOrUpdateStaticRouting(Station, B, 0, 0);

            Assert.That(Hubs(routing), Is.EquivalentTo(new NetworkingNode_Id?[] { A, B }));

        }

        #endregion

    }

}
