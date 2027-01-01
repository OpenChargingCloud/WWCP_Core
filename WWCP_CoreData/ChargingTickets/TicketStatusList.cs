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

using System.Diagnostics.CodeAnalysis;

using org.GraphDefined.Vanaheimr.Illias;
using org.GraphDefined.Vanaheimr.COSE;
using org.GraphDefined.Vanaheimr.MetrologicalCBOR;

#endregion

namespace cloud.charging.open.protocols.WWCP.ChargingTickets
{

    /// <summary>
    /// The status of an EMSP's charging tickets, as a station that decides on
    /// a ticket by itself needs it: the ids of the tickets taken back that
    /// are not over yet, signed by the ticket issuer, and until when the list
    /// may be believed - the payload of a COSE_Sign of
    /// "application/ticket-status+cbor".
    /// </summary>
    /// <remarks>
    /// <code>
    /// {
    ///   "typ":      "TicketStatus",
    ///   "v":        1,
    ///   "emsp":     "DE*GDF",
    ///   "iat":      1798761600,             ; signed at, seconds since 1970
    ///   "exp":      1798848000,             ; believed until
    ///   "revoked":  [ h'16 bytes', ... ]    ; sorted byte for byte, each once
    /// }
    /// </code>
    /// A station keeps the list with the latest "iat" it was given, and
    /// starts no charge on a ticket of this EMSP by itself once its "exp" is
    /// past: what it does not know of the tickets taken back since, it does
    /// not risk. A ticket that is over leaves the list - it is refused for
    /// being over.
    /// </remarks>
    /// <param name="EMSP">The EMSP whose tickets these are, as its party: "DE*GDF".</param>
    /// <param name="IssuedAt">When the list was signed.</param>
    /// <param name="NotAfter">Until when the list may be believed.</param>
    /// <param name="Revoked">The ids of the tickets taken back that are not over yet.</param>
    public sealed record TicketStatusList(String                  EMSP,
                                          DateTimeOffset          IssuedAt,
                                          DateTimeOffset          NotAfter,
                                          IReadOnlyList<Byte[]>   Revoked)
    {

        #region Data

        /// <summary>The "typ" of a status list.</summary>
        public const String  Type         = "TicketStatus";

        /// <summary>The version of the status list written here.</summary>
        public const Int32   Version      = 1;

        /// <summary>The content type in the protected header of its COSE_Sign.</summary>
        public const String  ContentType  = "application/ticket-status+cbor";

        /// <summary>The length of a ticket's id.</summary>
        public const Int32   IdLength     = 16;

        private static readonly CBORWriterOptions  Deterministic  = new () { Deterministic = true };

        #endregion


        #region Sorted(Ids)

        /// <summary>
        /// The ids sorted byte for byte, each once - as a list says them.
        /// </summary>
        public static IReadOnlyList<Byte[]> Sorted(IEnumerable<Byte[]> Ids)

            => [.. Ids.DistinctBy (Convert.ToHexString).
                       OrderBy    (id => id, ByteOrder.Instance)];

        #endregion

        #region IsRevoked(Id)

        /// <summary>
        /// Whether the ticket of the given id is on the list.
        /// </summary>
        public Boolean IsRevoked(Byte[] Id)

            => Revoked.Any(revoked => revoked.AsSpan().SequenceEqual(Id));

        #endregion

        #region Encode()

        /// <summary>
        /// The payload as deterministic CBOR.
        /// </summary>
        public Byte[] Encode()

            => CBORValue.FromMap([
                   new ("typ",      Type),
                   new ("v",        (Int64) Version),
                   new ("emsp",     EMSP),
                   new ("iat",      IssuedAt.ToUnixTimeSeconds()),
                   new ("exp",      NotAfter.ToUnixTimeSeconds()),
                   new ("revoked",  CBORValue.FromArray(Sorted(Revoked).Select(CBORValue.FromBytes)))
               ]).ToByteArray(Deterministic);

        #endregion

        #region (static) TryDecode(Payload, out List, out Error)

        /// <summary>
        /// A status list as its payload says it - every field there, the ids
        /// of 16 bytes, sorted and each once.
        /// </summary>
        public static Boolean TryDecode(Byte[]                                     Payload,
                                        [NotNullWhen(true)]  out TicketStatusList? List,
                                        [NotNullWhen(false)] out String?           Error)
        {

            List = null;

            try
            {

                String?        type     = null;
                Int64?         version  = null;
                String?        emsp     = null;
                Int64?         issued   = null;
                Int64?         until    = null;
                List<Byte[]>?  revoked  = null;

                foreach (var (name, value) in CBORValue.Parse(Payload).AsMap())
                {

                    if (!name.TryGetText(out var text))
                        continue;

                    switch (text)
                    {
                        case "typ":      type     = value.AsText();   break;
                        case "v":        version  = value.AsInt64();  break;
                        case "emsp":     emsp     = value.AsText();   break;
                        case "iat":      issued   = value.AsInt64();  break;
                        case "exp":      until    = value.AsInt64();  break;
                        case "revoked":  revoked  = [.. value.AsArray().Select(id => id.AsBytes())];  break;
                    }

                }

                if (type != Type || version != Version)
                {
                    Error = $"It is no status list of charging tickets this EMSP knows: \"typ\" has to say \"{Type}\" and \"v\" {Version}.";
                    return false;
                }

                if (String.IsNullOrWhiteSpace(emsp) || issued is null || until is null || revoked is null)
                {
                    Error = "A status list of charging tickets names its EMSP (\"emsp\"), when it was signed (\"iat\"), until when it is believed (\"exp\") and the tickets taken back (\"revoked\").";
                    return false;
                }

                if (until <= issued)
                {
                    Error = "A status list of charging tickets is believed for some time after it was signed: \"exp\" after \"iat\".";
                    return false;
                }

                if (revoked.Any(id => id.Length != IdLength))
                {
                    Error = $"Every id on a status list of charging tickets is the id of a ticket, {IdLength} bytes.";
                    return false;
                }

                for (var at = 1; at < revoked.Count; at++)
                    if (ByteOrder.Instance.Compare(revoked[at - 1], revoked[at]) >= 0)
                    {
                        Error = "The ids on a status list of charging tickets are sorted byte for byte, and each is there once.";
                        return false;
                    }

                List   = new TicketStatusList(emsp,
                                              DateTimeOffset.FromUnixTimeSeconds(issued.Value),
                                              DateTimeOffset.FromUnixTimeSeconds(until. Value),
                                              revoked);
                Error  = null;
                return true;

            }
            catch (Exception e) when (e is CBORException or COSEException or InvalidOperationException or FormatException or OverflowException or ArgumentOutOfRangeException)
            {
                Error = $"It is no status list of charging tickets: {e.Message}";
                return false;
            }

        }

        #endregion

        #region (static) TryVerify(Message, Issuers, out List, out Error)

        /// <summary>
        /// A status list as a station reads it: a COSE_Sign of its content
        /// type, signed by one of the ticket issuers it believes - each with
        /// its own algorithm - and its payload a status list.
        /// </summary>
        /// <param name="Message">The COSE_Sign, as the EMSP signed it.</param>
        /// <param name="Issuers">The ticket issuers believed: their public keys, algorithms and key ids.</param>
        public static Boolean TryVerify(Byte[]                                                                            Message,
                                        IEnumerable<(Org.BouncyCastle.Crypto.AsymmetricKeyParameter Key, COSEAlgorithm Algorithm, Byte[] KeyId)>  Issuers,
                                        [NotNullWhen(true)]  out TicketStatusList?                                        List,
                                        [NotNullWhen(false)] out String?                                                  Error)
        {

            List = null;

            if (!COSESign.TryParse(Message, out var message, out var error) || message.Payload is null)
            {
                Error = $"The status list is no COSE_Sign with its payload{(error is not null ? $": {error}" : ".")}";
                return false;
            }

            if (message.ProtectedHeader.ContentType?.TryGetText(out var contentType) != true || contentType != ContentType)
            {
                Error = $"The body's protected header of a status list says it is \"{ContentType}\".";
                return false;
            }

            var issuers = Issuers.ToArray();

            if (!message.Signatures.Any(signature => issuers.Any(issuer => ChargingTicket.KeyIdOf(signature)?.SequenceEqual(issuer.KeyId) == true &&
                                                                           ChargingTicket.Verifies(issuer.Key, message, signature, issuer.Algorithm))))
            {
                Error = "The status list is not signed by a ticket issuer believed here.";
                return false;
            }

            return TryDecode(message.Payload, out List, out Error);

        }

        #endregion


        #region (private) ByteOrder

        private sealed class ByteOrder : IComparer<Byte[]>
        {

            public static readonly ByteOrder Instance = new();

            public Int32 Compare(Byte[]? A, Byte[]? B)
                => (A ?? []).AsSpan().SequenceCompareTo(B ?? []);

        }

        #endregion

    }

}
