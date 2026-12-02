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

using System.Collections.Concurrent;

using NUnit.Framework;

using cloud.charging.open.protocols.WWCP.NetworkingNode;

#endregion

namespace cloud.charging.open.protocols.WWCP.UnitTests.NetworkingNode
{

    /// <summary>
    /// Every request of a node has an id of its own, however many are made at
    /// once.
    /// </summary>
    /// <remarks>
    /// The counter was incremented, and then read again: two requests made at
    /// the same moment - a charging station telling its CSMS and its successor
    /// how its EVSEs stand, once both accepted it - could both get the id of
    /// the second. The answer of one back end was then taken for the answer of
    /// the other, and the request still waiting for its own ran into its timeout,
    /// holding up everything after it to that back end.
    /// </remarks>
    [TestFixture]
    public class NextRequestIdTests
    {

        #region (class) Node

        private sealed class Node : AWWCPNetworkingNode
        {
            public Node()
                : base(NetworkingNode_Id.Parse("request-ids"),
                       DisableSendHeartbeats:    true,
                       DisableMaintenanceTasks:  true)
            { }
        }

        #endregion


        #region RequestIdsMadeAtOnce_AreAllDifferent()

        [Test]
        public void RequestIdsMadeAtOnce_AreAllDifferent()
        {

            const Int32 threads    = 16;
            const Int32 perThread  = 20_000;

            var node   = new Node();
            var ids    = new ConcurrentBag<String>();
            var start  = new Barrier(threads);

            var workers = Enumerable.Range(0, threads).
                              Select(_ => new Thread(() => {

                                  var mine = new List<String>(perThread);

                                  start.SignalAndWait();

                                  for (var i = 0; i < perThread; i++)
                                      mine.Add(node.NextRequestId.ToString());

                                  foreach (var id in mine)
                                      ids.Add(id);

                              })).
                              ToArray();

            foreach (var worker in workers)
                worker.Start();

            foreach (var worker in workers)
                worker.Join();

            var twice = ids.GroupBy(id => id).Count(group => group.Count() > 1);

            Assert.That(twice, Is.Zero, $"{twice} of {threads * perThread} request ids were given out more than once");

        }

        #endregion

    }

}
