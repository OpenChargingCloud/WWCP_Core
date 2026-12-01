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

using Newtonsoft.Json.Linq;

using NUnit.Framework;

using cloud.charging.open.protocols.WWCP.NetworkingNode;

#endregion

namespace cloud.charging.open.protocols.WWCP.UnitTests.NetworkingNode
{

    /// <summary>
    /// A queue for each peer a node tells things to (section 11.4.1 of EVQI
    /// Transport): a peer out of reach holds up only what is meant for it and
    /// is never handed what is meant for another; what a peer that has not
    /// accepted the node yet waits for is held until it is ready; and what a
    /// queue let go of is told.
    /// </summary>
    [TestFixture]
    public class PeerQueuesTests
    {

        #region Data

        private static readonly NetworkingNode_Id  Primary    = NetworkingNode_Id.Parse("connection-primary");
        private static readonly NetworkingNode_Id  Secondary  = NetworkingNode_Id.Parse("connection-secondary");

        private MessageQueue                                                    primaryQueue  = new();
        private readonly ConcurrentQueue<(String Kind, NetworkingNode_Id To)>   sent          = new();
        private readonly ConcurrentQueue<(Int64 Dropped, NetworkingNode_Id To)> told          = new();
        private readonly HashSet<NetworkingNode_Id>                             away          = [];
        private          Boolean                                                tellingFails;
        private          Action?                                                whileSending;

        #endregion

        #region SetUp

        [SetUp]
        public void SetUp()
        {
            primaryQueue  = new MessageQueue();
            tellingFails  = false;
            whileSending  = null;
            sent.Clear();
            told.Clear();
            away.Clear();
        }

        #endregion

        #region (private) NewPeerQueues()

        /// <summary>
        /// Queues that send to whoever is not away, and tell of an overflow unless
        /// telling is to fail.
        /// </summary>
        private PeerQueues NewPeerQueues()

            => new (
                   Primary,
                   () => primaryQueue,
                   (message, to) => {
                       if (away.Contains(to))
                           return Task.FromResult(false);
                       sent.Enqueue((message.Kind, to));
                       whileSending?.Invoke();
                       return Task.FromResult(true);
                   },
                   (dropped, to) => {
                       if (tellingFails || away.Contains(to))
                           return Task.FromResult(false);
                       told.Enqueue((dropped, to));
                       return Task.FromResult(true);
                   }
               );

        private static JObject Payload(Int32 Number)
            => new (new JProperty("n", Number));

        #endregion


        #region ThePrimarysQueueIsTheOneGiven()

        [Test]
        public void ThePrimarysQueueIsTheOneGiven()
        {

            var queues = NewPeerQueues();

            Assert.That(queues.QueueFor(Primary), Is.SameAs(primaryQueue));

        }

        #endregion

        #region ASecondaryHasAQueueOfItsOwn_BoundedAsThePaperSays()

        /// <summary>
        /// 10,000 messages or 7 days: question 19 of EVQI Transport.
        /// </summary>
        [Test]
        public void ASecondaryHasAQueueOfItsOwn_BoundedAsThePaperSays()
        {

            var queues  = NewPeerQueues();
            var queue   = queues.QueueFor(Secondary);

            Assert.Multiple(() => {

                Assert.That(queue,                         Is.Not.SameAs(primaryQueue));
                Assert.That(queues.QueueFor(Secondary),    Is.SameAs(queue), "a second ask made a second queue");
                Assert.That(queue.MaxMessages,             Is.EqualTo(10_000));
                Assert.That(queue.MaxAge,                  Is.EqualTo(TimeSpan.FromDays(7)));
                Assert.That(queues.Destinations,           Is.EqualTo(new[] { Primary, Secondary }));

            });

        }

        #endregion

        #region APeerOutOfReach_HoldsUpOnlyItsOwn()

        /// <summary>
        /// The secondary is away: what waits for it stays, and what waits for
        /// the primary goes - to the primary, and only there.
        /// </summary>
        [Test]
        public async Task APeerOutOfReach_HoldsUpOnlyItsOwn()
        {

            var queues = NewPeerQueues();

            queues.QueueFor(Secondary).Enqueue("ForTheSecondary", Payload(1), QueuedMessageClass.Evidence);
            queues.QueueFor(Primary).  Enqueue("ForThePrimary",   Payload(2), QueuedMessageClass.Evidence);

            away.Add(Secondary);

            var toTheSecondary  = await queues.FlushAsync(Secondary);
            var toThePrimary    = await queues.FlushAsync(Primary);

            Assert.Multiple(() => {

                Assert.That(toTheSecondary,                             Is.Zero);
                Assert.That(toThePrimary,                               Is.EqualTo(1));
                Assert.That(queues.QueueFor(Secondary).Pending.Count,   Is.EqualTo(1), "what waits for the secondary went");
                Assert.That(primaryQueue.Pending,                       Is.Empty);
                Assert.That(sent,                                       Is.EqualTo(new[] { ("ForThePrimary", Primary) }),
                            "a message went somewhere else than to the peer it waited for");

            });

        }

        #endregion

        #region AHeldPeer_IsNotTried_UntilItIsReleased()

        /// <summary>
        /// What waits for a peer not ready to be sent to stays, is not due to be
        /// tried again, and goes, in its order, once the peer is released.
        /// </summary>
        [Test]
        public async Task AHeldPeer_IsNotTried_UntilItIsReleased()
        {

            var queues = NewPeerQueues();

            queues.Hold(Secondary, true);
            queues.QueueFor(Secondary).Enqueue("First",  Payload(1));
            queues.QueueFor(Secondary).Enqueue("Second", Payload(2));

            await Assert.MultipleAsync(async () => {

                Assert.That(await queues.FlushAsync(Secondary),  Is.Zero);
                Assert.That(sent,                                Is.Empty);
                Assert.That(queues.DueForRetry(),                Is.Empty, "a held peer was due to be tried again");

            });

            var taken = await queues.Release(Secondary);

            Assert.Multiple(() => {
                Assert.That(taken,                     Is.EqualTo(2));
                Assert.That(queues.IsHeld(Secondary),  Is.False);
                Assert.That(sent,                      Is.EqualTo(new[] { ("First", Secondary), ("Second", Secondary) }));
            });

        }

        #endregion

        #region APeerHeldWhileItIsSentTo_GetsNothingMore()

        /// <summary>
        /// A peer held while its queue is being sent - its connection went, and
        /// it has to accept the node again - gets nothing after the message
        /// under way: the rest waits for it to be ready again.
        /// </summary>
        [Test]
        public async Task APeerHeldWhileItIsSentTo_GetsNothingMore()
        {

            var queues = NewPeerQueues();

            for (var number = 1; number <= 3; number++)
                primaryQueue.Enqueue("Event", Payload(number));

            whileSending = () => queues.Hold(Primary, true);

            var taken = await queues.FlushAsync(Primary);

            Assert.Multiple(() => {
                Assert.That(taken,                       Is.EqualTo(1));
                Assert.That(primaryQueue.Pending.Count,  Is.EqualTo(2));
            });

        }

        #endregion

        #region AnOverflowIsTold_BeforeTheRest_AndOnce()

        /// <summary>
        /// Messages let go for room are told of, before what is left goes, and
        /// once.
        /// </summary>
        [Test]
        public async Task AnOverflowIsTold_BeforeTheRest_AndOnce()
        {

            primaryQueue  = new MessageQueue(MaxMessages: 2);

            var queues    = NewPeerQueues();

            for (var number = 1; number <= 5; number++)
                primaryQueue.Enqueue("Event", Payload(number));

            await queues.FlushAsync(Primary);

            Assert.Multiple(() => {
                Assert.That(told,  Is.EqualTo(new[] { (3L, Primary) }), "the primary was not told how many it will not get");
                Assert.That(sent,  Has.Count.EqualTo(2));
            });

            primaryQueue.Enqueue("Event", Payload(6));

            await queues.FlushAsync(Primary);

            Assert.That(told, Has.Count.EqualTo(1), "the same messages let go were told of twice");

        }

        #endregion

        #region ATellingThatFails_IsTriedAgain_AndHoldsUpTheRest()

        [Test]
        public async Task ATellingThatFails_IsTriedAgain_AndHoldsUpTheRest()
        {

            primaryQueue  = new MessageQueue(MaxMessages: 1);

            var queues    = NewPeerQueues();

            primaryQueue.Enqueue("Event", Payload(1));
            primaryQueue.Enqueue("Event", Payload(2));

            tellingFails = true;

            await Assert.MultipleAsync(async () => {
                Assert.That(await queues.FlushAsync(Primary),  Is.Zero);
                Assert.That(sent,                              Is.Empty, "what is left went before the primary was told of what was let go");
            });

            tellingFails = false;

            await Assert.MultipleAsync(async () => {
                Assert.That(await queues.FlushAsync(Primary),  Is.EqualTo(1));
                Assert.That(told,                              Is.EqualTo(new[] { (1L, Primary) }));
            });

        }

        #endregion

    }

}
