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

using System.Text;
using System.Globalization;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

#endregion

namespace cloud.charging.open.protocols.WWCP.NetworkingNode
{

    /// <summary>
    /// What a queued message is worth where its queue is full: the classes
    /// in the order they are let go of - an ordinary message first, a
    /// transaction message last of all (question 19 of EVQI Transport).
    /// </summary>
    public enum QueuedMessageClass
    {

        /// <summary>
        /// Let go of first: an event of a monitor, a status that a later one
        /// says again.
        /// </summary>
        Ordinary,

        /// <summary>
        /// Kept before the ordinary ones: a security event.
        /// </summary>
        Evidence,

        /// <summary>
        /// Kept before everything else: what a transaction is billed by,
        /// which nothing later says again.
        /// </summary>
        Transaction

    }


    /// <summary>
    /// A message a node keeps until the peer it is meant for took it.
    /// </summary>
    /// <param name="Id">What tells it apart from every other one in the queue.</param>
    /// <param name="Kind">What it is sent as: "SecurityEventNotification", "NotifyEvent".</param>
    /// <param name="Queued">When it was queued.</param>
    /// <param name="Payload">What it says, as its request says it.</param>
    /// <param name="Class">What it is worth where the queue is full.</param>
    public sealed record QueuedMessage(String              Id,
                                       String              Kind,
                                       DateTimeOffset      Queued,
                                       JObject             Payload,
                                       QueuedMessageClass  Class)
    {

        #region Properties

        /// <summary>
        /// Whether it is kept before the ordinary ones where the queue is full:
        /// what a line said of it before there were classes, and still says for
        /// a node that reads no class.
        /// </summary>
        public Boolean Evidence
            => Class != QueuedMessageClass.Ordinary;

        #endregion


        #region (static) AsText(Class) / TryParseClass(Text, out Class)

        /// <summary>
        /// A class as a line of the queue's file says it: "ordinary",
        /// "evidence", "transaction".
        /// </summary>
        public static String AsText(QueuedMessageClass Class)

            => Class switch {
                   QueuedMessageClass.Evidence     => "evidence",
                   QueuedMessageClass.Transaction  => "transaction",
                   _                               => "ordinary"
               };

        /// <summary>
        /// A class as a line of the queue's file says it.
        /// </summary>
        public static Boolean TryParseClass(String?                 Text,
                                            out QueuedMessageClass  Class)
        {

            Class = QueuedMessageClass.Ordinary;

            switch (Text?.Trim().ToLowerInvariant())
            {

                case "ordinary":     Class = QueuedMessageClass.Ordinary;     return true;
                case "evidence":     Class = QueuedMessageClass.Evidence;     return true;
                case "transaction":  Class = QueuedMessageClass.Transaction;  return true;

                default:             return false;

            }

        }

        #endregion

        #region ToJSON()

        /// <summary>
        /// The message as one line of the queue's file.
        /// </summary>
        /// <remarks>
        /// "evidence" beside "class": a node that reads no class keeps what is
        /// worth more than an ordinary message as it kept a security event.
        /// </remarks>
        public JObject ToJSON()

            => new (
                   new JProperty("id",        Id),
                   new JProperty("kind",      Kind),
                   new JProperty("queued",    Queued.ToString("o")),
                   new JProperty("evidence",  Evidence),
                   new JProperty("class",     AsText(Class)),
                   new JProperty("payload",   Payload)
               );

        #endregion

        #region (static) TryParse(Line)

        /// <summary>
        /// A line of the queue's file, or null where it is not one.
        /// </summary>
        /// <remarks>
        /// A line without a class - written before there were classes - is
        /// evidence where it says so, and ordinary where it does not. A class
        /// that is not known here is read as what "evidence" says, rather than
        /// losing the line.
        /// </remarks>
        public static QueuedMessage? TryParse(String Line)
        {

            try
            {

                // Strings that look like a time stay strings: what is sent is
                // what was queued.
                using var reader = new JsonTextReader(new StringReader(Line)) { DateParseHandling = DateParseHandling.None };

                if (JObject.Load(reader) is JObject json                       &&
                    json.Value<String>("id")      is String  id                &&
                    json.Value<String>("kind")    is String  kind              &&
                    json.Value<String>("queued")  is String  queued            &&
                    DateTimeOffset.TryParse(queued, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) &&
                    json["payload"]               is JObject payload)
                {

                    if (!TryParseClass(json.Value<String>("class"), out var @class))
                        @class = json.Value<Boolean?>("evidence") == true
                                     ? QueuedMessageClass.Evidence
                                     : QueuedMessageClass.Ordinary;

                    return new QueuedMessage(id, kind, at, payload, @class);

                }

            }
            catch (JsonException)
            { }
            catch (InvalidCastException)
            { }
            catch (FormatException)
            { }

            return null;

        }

        #endregion

    }


    /// <summary>
    /// The messages a node keeps for one peer while it is out of reach: in
    /// the order they were queued, written to a file after every change where
    /// it was given one, so that they outlive a restart.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Bounded, so that a long outage cannot fill the disk: at most
    /// <see cref="MaxMessages"/>, and none older than <see cref="MaxAge"/>.
    /// Where it is full, the oldest message of the lowest class goes first -
    /// every ordinary message before any evidence, and every evidence before
    /// any transaction message (see <see cref="QueuedMessageClass"/>). Every
    /// message let go is counted in <see cref="Dropped"/>.
    /// </para>
    /// <para>
    /// A line of the file that cannot be read is skipped at the start and
    /// gone with the next write: the rest of the queue is worth more than
    /// refusing it all. The file is the one OCPP's offline queue wrote, one
    /// message to a line: a line of it is read as it was.
    /// </para>
    /// </remarks>
    public sealed class MessageQueue
    {

        #region Data

        /// <summary>
        /// The most messages kept, by default.
        /// </summary>
        public const Int32 DefaultMaxMessages = 1000;

        /// <summary>
        /// The oldest a message kept may be, by default.
        /// </summary>
        public static readonly TimeSpan DefaultMaxAge = TimeSpan.FromDays(30);

        private readonly Lock                 gate      = new();
        private readonly List<QueuedMessage>  messages  = [];
        private readonly TimeProvider         clock;

        #endregion

        #region Properties

        /// <summary>
        /// The file the queue is kept in, or null where it is kept in memory alone.
        /// </summary>
        public String?   Path           { get; }

        /// <summary>
        /// The most messages it keeps.
        /// </summary>
        public Int32     MaxMessages    { get; }

        /// <summary>
        /// The oldest a message it keeps may be.
        /// </summary>
        public TimeSpan  MaxAge         { get; }

        /// <summary>
        /// How many messages were let go for room or for age since it was made.
        /// </summary>
        public Int64     Dropped
        {
            get
            {
                lock (gate)
                    return dropped;
            }
        }

        private Int64 dropped;

        /// <summary>
        /// The messages waiting, oldest first.
        /// </summary>
        public IReadOnlyList<QueuedMessage> Pending
        {
            get
            {
                lock (gate)
                    return [.. messages];
            }
        }

        #endregion

        #region Constructor(s)

        /// <summary>
        /// A queue of messages, read from the given file where it is there.
        /// </summary>
        /// <param name="Path">The file to keep it in; null to keep it in memory alone.</param>
        /// <param name="MaxMessages">The most messages it keeps.</param>
        /// <param name="MaxAge">The oldest a message it keeps may be.</param>
        /// <param name="Clock">What says when a message was queued, and how old it is.</param>
        public MessageQueue(String?        Path          = null,
                            Int32          MaxMessages   = DefaultMaxMessages,
                            TimeSpan?      MaxAge        = null,
                            TimeProvider?  Clock         = null)
        {

            if (MaxMessages < 1)
                throw new ArgumentOutOfRangeException(nameof(MaxMessages), "A queue keeps at least one message.");

            this.Path         = Path;
            this.MaxMessages  = MaxMessages;
            this.MaxAge       = MaxAge ?? DefaultMaxAge;
            this.clock        = Clock  ?? TimeProvider.System;

            if (Path is not null && File.Exists(Path))
            {

                lock (gate)
                {

                    foreach (var line in File.ReadAllLines(Path, Encoding.UTF8))
                        if (line.Trim().Length > 0 && QueuedMessage.TryParse(line) is QueuedMessage message)
                            messages.Add(message);

                    Prune();

                }

            }

        }

        #endregion


        #region Enqueue(Kind, Payload, Class = Ordinary)

        /// <summary>
        /// Keep a message until it is taken away again, and say which it is.
        /// </summary>
        /// <param name="Kind">What it is sent as.</param>
        /// <param name="Payload">What it says.</param>
        /// <param name="Class">What it is worth where the queue is full.</param>
        public QueuedMessage Enqueue(String              Kind,
                                     JObject             Payload,
                                     QueuedMessageClass  Class   = QueuedMessageClass.Ordinary)
        {

            var message = new QueuedMessage(Guid.NewGuid().ToString("N"), Kind, clock.GetUtcNow(), Payload, Class);

            lock (gate)
            {
                messages.Add(message);
                Prune();
                Write();
            }

            return message;

        }

        #endregion

        #region Remove(Message)

        /// <summary>
        /// Let a message go: its peer took it.
        /// </summary>
        public void Remove(QueuedMessage Message)
        {
            lock (gate)
            {
                if (messages.RemoveAll(message => message.Id == Message.Id) > 0)
                    Write();
            }
        }

        #endregion


        #region (private) Prune() / Write()

        /// <summary>
        /// Let go of what is too old, and of what there is no room for.
        /// Called with the gate held.
        /// </summary>
        private void Prune()
        {

            var oldest = clock.GetUtcNow() - MaxAge;

            dropped += messages.RemoveAll(message => message.Queued < oldest);

            while (messages.Count > MaxMessages)
            {

                // The lowest class there is, and of it the oldest: the
                // messages are in the order they were queued.
                var lowest = messages.Min(message => message.Class);

                messages.RemoveAt(messages.FindIndex(message => message.Class == lowest));
                dropped++;

            }

        }

        /// <summary>
        /// Write the queue to its file, one message to a line, as a whole:
        /// written beside it first and moved over it, so that a crash leaves
        /// the old queue or the new one and never half of one.
        /// Called with the gate held.
        /// </summary>
        private void Write()
        {

            if (Path is null)
                return;

            if (System.IO.Path.GetDirectoryName(Path) is String directory && directory.Length > 0)
                Directory.CreateDirectory(directory);

            var temporary = Path + ".new";

            File.WriteAllLines(temporary,
                               messages.Select(message => message.ToJSON().ToString(Formatting.None)),
                               new UTF8Encoding(false));

            File.Move(temporary, Path, overwrite: true);

        }

        #endregion

    }

}
