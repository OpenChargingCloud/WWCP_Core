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

#endregion

namespace cloud.charging.open.protocols.WWCP.NetworkingNode
{

    /// <summary>
    /// What a node keeps for the peers it tells things to: a queue for each of
    /// them, held until the peer is ready, sent and tried again on its own
    /// (section 11.4.1 of EVQI Transport).
    /// </summary>
    /// <remarks>
    /// <para>
    /// A queue per peer keeps the peers apart: one out of reach for hours holds
    /// up only what is meant for it, and is never handed what is meant for
    /// another. Messages to one peer leave in the order they were queued; there
    /// is no order across peers.
    /// </para>
    /// <para>
    /// The queue of the primary - the destination a node sends its own messages
    /// to - is given, and bounded as its owner says. A queue for any other
    /// destination, a secondary's, is made the first time something is queued
    /// for it, in memory, and bounded to <see cref="SecondaryMaxMessages"/>
    /// messages and <see cref="SecondaryMaxAge"/>.
    /// </para>
    /// <para>
    /// A queue that let go of messages for room or for age has its peer told
    /// so, by <c>TellOfOverflow</c>, before the next message it gets from that
    /// queue: how many there were. Told once, and again only for what is let
    /// go after.
    /// </para>
    /// <para>
    /// What waits for a peer that has not accepted this node yet is held: a
    /// protocol that registers first - OCPP, until its BootNotification is
    /// accepted - holds the queue, and releases it once the peer is ready to be
    /// sent to (<see cref="Release(NetworkingNode_Id)"/>).
    /// </para>
    /// </remarks>
    /// <param name="Primary">The destination a node sends its own messages to.</param>
    /// <param name="PrimaryQueue">The queue of that destination.</param>
    /// <param name="TrySend">Send one message to a destination, answering whether it was taken.</param>
    /// <param name="TellOfOverflow">Tell a destination how many messages of its queue were let go, answering whether it was told.</param>
    /// <param name="Clock">What says when it is.</param>
    public sealed class PeerQueues(NetworkingNode_Id                                          Primary,
                                   Func<MessageQueue>                                         PrimaryQueue,
                                   Func<QueuedMessage, NetworkingNode_Id, Task<Boolean>>      TrySend,
                                   Func<Int64, NetworkingNode_Id, Task<Boolean>>              TellOfOverflow,
                                   TimeProvider?                                              Clock   = null)
    {

        #region (class) PeerQueue

        private sealed class PeerQueue(MessageQueue? Queue)
        {

            /// <summary>
            /// The queue of a destination other than the primary; null for the primary's, which is asked for each time.
            /// </summary>
            public MessageQueue?   Queue      { get; } = Queue;

            public SemaphoreSlim   Flushing   { get; } = new (1, 1);
            public DateTimeOffset  NextTry    { get; set; }
            public Boolean         Held       { get; set; }

            /// <summary>
            /// How many of the queue's dropped messages its peer was told of.
            /// </summary>
            public Int64           Told       { get; set; }

        }

        #endregion

        #region Data

        /// <summary>
        /// The most messages kept for a destination other than the primary
        /// (question 19 of EVQI Transport).
        /// </summary>
        public const           Int32     SecondaryMaxMessages  = 10_000;

        /// <summary>
        /// The oldest a message kept for a destination other than the primary
        /// may be (question 19 of EVQI Transport).
        /// </summary>
        public static readonly TimeSpan  SecondaryMaxAge       = TimeSpan.FromDays(7);

        private readonly ConcurrentDictionary<NetworkingNode_Id, PeerQueue>  queues  = new();
        private readonly TimeProvider                                         clock   = Clock ?? TimeProvider.System;

        #endregion

        #region Properties

        /// <summary>
        /// The destination a node sends its own messages to.
        /// </summary>
        public NetworkingNode_Id               Primary       { get; } = Primary;

        /// <summary>
        /// How long to wait before a queue is tried again after its peer did not take a message.
        /// </summary>
        public TimeSpan                        Retry         { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Every destination something was queued for, the primary first.
        /// </summary>
        public IEnumerable<NetworkingNode_Id>  Destinations
            => [ Primary, .. queues.Keys.Where(destination => destination != Primary) ];

        #endregion


        #region QueueFor(Destination)

        /// <summary>
        /// The queue of the given destination: the given one for the primary,
        /// and one made the first time it is asked for any other.
        /// </summary>
        /// <param name="Destination">Where its messages go.</param>
        public MessageQueue QueueFor(NetworkingNode_Id Destination)

            => Destination == Primary
                   ? PrimaryQueue()
                   : QueueOf(Destination).Queue!;

        #endregion

        #region Hold(Destination, Held) / IsHeld(Destination)

        /// <summary>
        /// Let what is queued for the given destination wait, or go again: for a
        /// peer that has not accepted this node yet.
        /// </summary>
        /// <param name="Destination">Where its messages go.</param>
        /// <param name="Held">Whether they wait.</param>
        public void Hold(NetworkingNode_Id  Destination,
                         Boolean            Held)

            => QueueOf(Destination).Held = Held;

        /// <summary>
        /// Whether what is queued for the given destination waits.
        /// </summary>
        public Boolean IsHeld(NetworkingNode_Id Destination)

            => QueueOf(Destination).Held;

        #endregion

        #region Release(Destination)

        /// <summary>
        /// The given destination is ready to be sent to: what waits for it is
        /// no longer held, and is sent now. Answers how many were taken.
        /// </summary>
        /// <param name="Destination">Where the messages go.</param>
        public Task<Int32> Release(NetworkingNode_Id Destination)
        {

            QueueOf(Destination).Held = false;

            return FlushAsync(Destination);

        }

        #endregion

        #region FlushAsync(Destination)

        /// <summary>
        /// Send what is queued for the given destination, oldest first, until its
        /// peer does not take a message - which is tried again after
        /// <see cref="Retry"/>. Answers how many were taken.
        /// </summary>
        /// <param name="Destination">Where the messages go.</param>
        public async Task<Int32> FlushAsync(NetworkingNode_Id Destination)
        {

            var queueOf = QueueOf(Destination);

            // Held: nothing goes, and nothing was refused either, so the queue
            // is not put off until its next try.
            if (queueOf.Held)
                return 0;

            await queueOf.Flushing.WaitAsync();

            try
            {

                var queue  = QueueFor(Destination);
                var taken  = 0;

                // Told first how many it will not get, before it gets the rest.
                var dropped = queue.Dropped;

                if (dropped > queueOf.Told)
                {

                    if (!await TellOfOverflow(dropped - queueOf.Told, Destination))
                    {
                        queueOf.NextTry = clock.GetUtcNow() + Retry;
                        return 0;
                    }

                    queueOf.Told = dropped;

                }

                while (!queueOf.Held && queue.Pending.FirstOrDefault() is QueuedMessage message)
                {

                    if (!await TrySend(message, Destination))
                    {
                        queueOf.NextTry = clock.GetUtcNow() + Retry;
                        break;
                    }

                    queue.Remove(message);
                    taken++;

                }

                return taken;

            }
            finally
            {
                queueOf.Flushing.Release();
            }

        }

        #endregion

        #region DueForRetry()

        /// <summary>
        /// The destinations whose queue holds something, is not held, is not being
        /// sent, and whose time to be tried again has come - each put off by
        /// <see cref="Retry"/> from now, as it is about to be tried.
        /// </summary>
        public IReadOnlyList<NetworkingNode_Id> DueForRetry()
        {

            var now  = clock.GetUtcNow();
            var due  = new List<NetworkingNode_Id>();

            foreach (var destination in Destinations)
            {

                var queueOf = QueueOf(destination);

                if (queueOf.Held || now < queueOf.NextTry || queueOf.Flushing.CurrentCount == 0)
                    continue;

                var queue = QueueFor(destination);

                if (queue.Pending.Count == 0 && queue.Dropped <= queueOf.Told)
                    continue;

                queueOf.NextTry = now + Retry;
                due.Add(destination);

            }

            return due;

        }

        #endregion


        #region (private) QueueOf(Destination)

        private PeerQueue QueueOf(NetworkingNode_Id Destination)

            => queues.GetOrAdd(
                   Destination,
                   destination => new PeerQueue(destination == Primary
                                                    ? null
                                                    : new MessageQueue(
                                                          MaxMessages:  SecondaryMaxMessages,
                                                          MaxAge:       SecondaryMaxAge,
                                                          Clock:        clock
                                                      ))
               );

        #endregion

    }

}
