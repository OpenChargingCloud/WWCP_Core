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

using Newtonsoft.Json.Linq;

using NUnit.Framework;

using cloud.charging.open.protocols.WWCP.NetworkingNode;

#endregion

namespace cloud.charging.open.protocols.WWCP.UnitTests.NetworkingNode
{

    /// <summary>
    /// The queue messages wait in while their peer is out of reach: bounded by
    /// number and by age, letting the classes go in their order - ordinary,
    /// evidence, transaction -, and read back from its file, a file of OCPP's
    /// offline queue as well.
    /// </summary>
    [TestFixture]
    public class MessageQueueTests
    {

        #region (class) AClock

        private sealed class AClock : TimeProvider
        {
            public DateTimeOffset At { get; set; } = new (2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
            public override DateTimeOffset GetUtcNow() => At;
        }

        #endregion

        private static JObject Says(String Text)
            => new (new JProperty("text", Text));

        private static String[] TextsIn(MessageQueue Queue)
            => [.. Queue.Pending.Select(message => message.Payload.Value<String>("text")!)];

        private static String NewDirectory()
            => Path.Combine(Path.GetTempPath(), "wwcp-queue-" + Guid.NewGuid().ToString("N")[..12]);


        #region AFullQueueLetsTheClassesGoInTheirOrder()

        /// <summary>
        /// Full, the queue lets the oldest ordinary message go first, the oldest
        /// evidence only where no ordinary message is left, and a transaction
        /// message only where nothing else is - and counts them.
        /// </summary>
        [Test]
        public void AFullQueueLetsTheClassesGoInTheirOrder()
        {

            var queue = new MessageQueue(MaxMessages: 3);

            queue.Enqueue("TransactionEvent",          Says("transaction 1"), QueuedMessageClass.Transaction);
            queue.Enqueue("SecurityEventNotification", Says("security 1"),    QueuedMessageClass.Evidence);
            queue.Enqueue("NotifyEvent",               Says("event 1"),       QueuedMessageClass.Ordinary);
            queue.Enqueue("SecurityEventNotification", Says("security 2"),    QueuedMessageClass.Evidence);

            var afterOne    = TextsIn(queue);

            queue.Enqueue("TransactionEvent",          Says("transaction 2"), QueuedMessageClass.Transaction);

            var afterTwo    = TextsIn(queue);

            queue.Enqueue("TransactionEvent",          Says("transaction 3"), QueuedMessageClass.Transaction);

            var afterThree  = TextsIn(queue);

            queue.Enqueue("TransactionEvent",          Says("transaction 4"), QueuedMessageClass.Transaction);

            Assert.Multiple(() => {
                Assert.That(afterOne,        Is.EqualTo(new[] { "transaction 1", "security 1", "security 2" }),     "evidence went before an ordinary message");
                Assert.That(afterTwo,        Is.EqualTo(new[] { "transaction 1", "security 2", "transaction 2" }),  "a transaction message went before evidence");
                Assert.That(afterThree,      Is.EqualTo(new[] { "transaction 1", "transaction 2", "transaction 3" }));
                Assert.That(TextsIn(queue),  Is.EqualTo(new[] { "transaction 2", "transaction 3", "transaction 4" }), "of one class, not the oldest went");
                Assert.That(queue.Dropped,   Is.EqualTo(4));
            });

        }

        #endregion

        #region AMessageTooOldGoes_WhateverItsClass()

        /// <summary>
        /// A message older than the queue keeps any goes at the next change, a
        /// transaction message as well: age is no question of room.
        /// </summary>
        [Test]
        public void AMessageTooOldGoes_WhateverItsClass()
        {

            var clock = new AClock();
            var queue = new MessageQueue(MaxAge: TimeSpan.FromHours(1), Clock: clock);

            queue.Enqueue("TransactionEvent", Says("old"), QueuedMessageClass.Transaction);

            clock.At += TimeSpan.FromHours(2);

            queue.Enqueue("NotifyEvent", Says("new"));

            Assert.Multiple(() => {
                Assert.That(TextsIn(queue),  Is.EqualTo(new[] { "new" }));
                Assert.That(queue.Dropped,   Is.EqualTo(1));
            });

        }

        #endregion

        #region TheFileIsReadBack_AndALineThatIsNoneIsSkipped()

        /// <summary>
        /// The file holds the queue as it is, one message to a line, strings
        /// that look like a time kept as they were, and the class of each; a
        /// line that is no message is skipped when it is read back.
        /// </summary>
        [Test]
        public void TheFileIsReadBack_AndALineThatIsNoneIsSkipped()
        {

            var directory = NewDirectory();
            var file      = Path.Combine(directory, "queue.jsonl");

            try
            {

                var queue = new MessageQueue(file);

                queue.Enqueue("SecurityEventNotification", Says("2026-12-01T12:00:00.000Z"), QueuedMessageClass.Evidence);
                queue.Enqueue("NotifyEvent",               Says("second"));
                queue.Enqueue("TransactionEvent",          Says("third"),                    QueuedMessageClass.Transaction);
                queue.Remove(queue.Pending[1]);

                File.AppendAllText(file, "this is no message" + Environment.NewLine);

                var again = new MessageQueue(file);

                Assert.Multiple(() => {
                    Assert.That(TextsIn(again),                             Is.EqualTo(new[] { "2026-12-01T12:00:00.000Z", "third" }));
                    Assert.That(again.Pending.Select(message => message.Class), Is.EqualTo(new[] { QueuedMessageClass.Evidence, QueuedMessageClass.Transaction }));
                    Assert.That(again.Pending.Select(message => message.Id),    Is.EqualTo(queue.Pending.Select(message => message.Id)));
                });

            }
            finally
            {
                try { Directory.Delete(directory, recursive: true); } catch (IOException) { }
            }

        }

        #endregion

        #region ALineOfOCPPsOfflineQueue_IsReadAsItWas()

        /// <summary>
        /// A line OCPP's offline queue wrote - "evidence" and no class - is
        /// evidence where it says so and ordinary where it does not; a class not
        /// known here is read as "evidence" says.
        /// </summary>
        [Test]
        public void ALineOfOCPPsOfflineQueue_IsReadAsItWas()
        {

            var directory = NewDirectory();
            var file      = Path.Combine(directory, "queue.jsonl");

            try
            {

                Directory.CreateDirectory(directory);

                File.WriteAllLines(file, [
                    """{"id":"a1","kind":"SecurityEventNotification","queued":"2026-12-01T11:00:00.0000000+00:00","evidence":true,"payload":{"text":"security"}}""",
                    """{"id":"b2","kind":"NotifyEvent","queued":"2026-12-01T11:01:00.0000000+00:00","evidence":false,"payload":{"text":"event"}}""",
                    """{"id":"c3","kind":"Somewhat","queued":"2026-12-01T11:02:00.0000000+00:00","evidence":true,"class":"precious","payload":{"text":"unknown"}}"""
                ]);

                var queue = new MessageQueue(file, Clock: new AClock());

                Assert.Multiple(() => {
                    Assert.That(TextsIn(queue),                                  Is.EqualTo(new[] { "security", "event", "unknown" }));
                    Assert.That(queue.Pending.Select(message => message.Id),     Is.EqualTo(new[] { "a1", "b2", "c3" }));
                    Assert.That(queue.Pending.Select(message => message.Class),  Is.EqualTo(new[] { QueuedMessageClass.Evidence, QueuedMessageClass.Ordinary, QueuedMessageClass.Evidence }));
                });

            }
            finally
            {
                try { Directory.Delete(directory, recursive: true); } catch (IOException) { }
            }

        }

        #endregion

        #region ATransactionMessage_SaysItIsEvidence_ToANodeThatReadsNoClass()

        /// <summary>
        /// A line says "evidence" beside its class: an older node, which reads
        /// no class, keeps a transaction message as it keeps a security event,
        /// before an ordinary message.
        /// </summary>
        [Test]
        public void ATransactionMessage_SaysItIsEvidence_ToANodeThatReadsNoClass()
        {

            var queue = new MessageQueue();

            var lines = new[] {
                            queue.Enqueue("NotifyEvent",               Says("event")),
                            queue.Enqueue("SecurityEventNotification", Says("security"),    QueuedMessageClass.Evidence),
                            queue.Enqueue("TransactionEvent",          Says("transaction"), QueuedMessageClass.Transaction)
                        }.
                        Select(message => message.ToJSON()).
                        ToArray();

            Assert.Multiple(() => {
                Assert.That(lines.Select(line => line.Value<Boolean>("evidence")),  Is.EqualTo(new[] { false, true, true }));
                Assert.That(lines.Select(line => line.Value<String>("class")),      Is.EqualTo(new[] { "ordinary", "evidence", "transaction" }));
            });

        }

        #endregion

    }

}
