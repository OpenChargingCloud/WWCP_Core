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
using System.Security.Cryptography;

using org.GraphDefined.Vanaheimr.Illias;
using org.GraphDefined.Vanaheimr.COSE;
using org.GraphDefined.Vanaheimr.MetrologicalCBOR;

#endregion

namespace cloud.charging.open.protocols.WWCP.ChargingTickets
{

    /// <summary>
    /// A start or a stop request the holder of a charging ticket made: the
    /// payload of a COSE_Sign signed by the ticket's key alone, which this
    /// EMSP countersigns.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A CBOR map with text keys, the body's protected header naming which of
    /// the two it is:
    /// </para>
    /// <code>
    /// {3: "application/start-request+cbor"}
    /// {
    ///   "typ":    "StartRequest",
    ///   "v":      1,
    ///   "ticket": h'SHA-256 of the ticket, as this EMSP issued it',
    ///   "evse":   "DE*GEF*E2*1",
    ///   "at":     1793200000,                ; seconds since 1970
    ///   "nonce":  h'16 random bytes',
    ///   "proof":  h'...',                    ; optional
    ///   "tariff": "DE*GEF*T_DC"              ; optional
    /// }
    /// </code>
    /// <para>
    /// A stop request is a "StopRequest" of "application/stop-request+cbor",
    /// naming the start it ends by the SHA-256 of the start as this EMSP
    /// countersigned it ("start") rather than an EVSE.
    /// </para>
    /// <para>
    /// What this EMSP adds goes into the protected header of its own
    /// signature, where it is covered by that signature alone and the
    /// ticket key's stays good: the token of this start, the authorization
    /// reference, and when it signed. Nothing of what came is written anew -
    /// the body's protected header, the payload and the ticket key's signature
    /// are the bytes as they came.
    /// </para>
    /// <para>
    /// Version 2 is what a station offline takes (white paper "Charging
    /// Tickets", section 10.6): version 1 and the station's "challenge", 16
    /// bytes it requires, signed by the ticket's key alone and countersigned
    /// by nobody. A stop request of version 2 names the start it ends by the
    /// SHA-256 of the start request of version 2 as it was sent.
    /// </para>
    /// </remarks>
    public sealed class TicketRequest
    {

        #region Data

        /// <summary>What "typ" says of a start request, and of a stop request.</summary>
        public const String  StartType          = "StartRequest";
        public const String  StopType           = "StopRequest";

        /// <summary>The version of the payload.</summary>
        public const Int32   Version            = 1;

        /// <summary>The version of the payload a station offline takes: with the station's challenge.</summary>
        public const Int32   OfflineVersion     = 2;

        /// <summary>How long the challenge of a station is: 16 bytes.</summary>
        public const Int32   ChallengeLength    = 16;

        /// <summary>The content types the body's protected header names.</summary>
        public const String  StartContentType   = "application/start-request+cbor";
        public const String  StopContentType    = "application/stop-request+cbor";

        /// <summary>The labels of what this EMSP adds to the protected header of its signature.</summary>
        public const String  TokenLabel         = "token";
        public const String  AuthRefLabel       = "authRef";
        public const String  SignedAtLabel      = "iat";

        /// <summary>How far a request's "at" may be from this EMSP's clock, either way.</summary>
        public static readonly TimeSpan  ClockSkew  = TimeSpan.FromMinutes(5);

        #endregion

        #region Properties

        /// <summary>The COSE_Sign, as it was read.</summary>
        public COSESign        Message   { get; }

        /// <summary>"StartRequest" or "StopRequest".</summary>
        public String          Type      { get; }

        /// <summary>The SHA-256 of the ticket it names.</summary>
        public Byte[]          Ticket    { get; }

        /// <summary>When its holder asked.</summary>
        public DateTimeOffset  At        { get; }

        /// <summary>Sixteen random bytes, used once.</summary>
        public Byte[]          Nonce     { get; }

        /// <summary>The EVSE a start request names, as the roaming network names it; null in a stop request.</summary>
        public String?         EVSE      { get; }

        /// <summary>The SHA-256 of the countersigned start a stop request ends; null in a start request.
        /// In version 2: the SHA-256 of the start request of version 2 as it was sent.</summary>
        public Byte[]?         Start     { get; }

        /// <summary>The version of the payload: 1, or 2 for a station offline.</summary>
        public Int32           RequestVersion    { get; }

        /// <summary>The 16 bytes the station gave as its challenge; version 2 alone, null in version 1.</summary>
        public Byte[]?         Challenge         { get; }

        /// <summary>The nonce as hex, upper case.</summary>
        public String          NonceText
            => Convert.ToHexString(Nonce);

        #endregion

        #region Constructor(s)

        private TicketRequest(COSESign        Message,
                              String          Type,
                              Byte[]          Ticket,
                              DateTimeOffset  At,
                              Byte[]          Nonce,
                              String?         EVSE,
                              Byte[]?         Start,
                              Int32           RequestVersion,
                              Byte[]?         Challenge)
        {
            this.Message         = Message;
            this.Type            = Type;
            this.Ticket          = Ticket;
            this.At              = At;
            this.Nonce           = Nonce;
            this.EVSE            = EVSE;
            this.Start           = Start;
            this.RequestVersion  = RequestVersion;
            this.Challenge       = Challenge;
        }

        #endregion


        #region (static) TryParse(Bytes, Type, out Request, out Error)

        /// <summary>
        /// A start request ("StartRequest") or a stop request ("StopRequest")
        /// of version 1: a COSE_Sign of its content type, its payload of its
        /// type and version, with what that type has to name.
        /// </summary>
        public static Boolean TryParse(Byte[]                                   Bytes,
                                       String                                   Type,
                                       [NotNullWhen(true)]  out TicketRequest?  Request,
                                       [NotNullWhen(false)] out String?         Error)

            => TryParse(Bytes, Type, Version, out Request, out Error);

        #endregion

        #region (static) TryParse(Bytes, Type, ExpectedVersion, out Request, out Error)

        /// <summary>
        /// A start request ("StartRequest") or a stop request ("StopRequest")
        /// of the given version: 1, or 2 - which a station offline takes, and
        /// which has to carry the station's challenge of 16 bytes.
        /// </summary>
        public static Boolean TryParse(Byte[]                                   Bytes,
                                       String                                   Type,
                                       Int32                                    ExpectedVersion,
                                       [NotNullWhen(true)]  out TicketRequest?  Request,
                                       [NotNullWhen(false)] out String?         Error)
        {

            Request = null;

            if (ExpectedVersion is not (Version or OfflineVersion))
                throw new ArgumentOutOfRangeException(nameof(ExpectedVersion), ExpectedVersion, $"A start or a stop request is of version {Version} or {OfflineVersion}.");

            var what         = Type == StartType ? "start request" : "stop request";
            var contentType  = Type == StartType ? StartContentType : StopContentType;

            if (!COSESign.TryParse(Bytes, out var message, out var error))
            {
                Error = $"The {what} is no COSE_Sign: {error}";
                return false;
            }

            if (message.Payload is null)
            {
                Error = $"A {what} carries its payload: it is not detached.";
                return false;
            }

            if (message.ProtectedHeader.ContentType?.TryGetText(out var named) != true || named != contentType)
            {
                Error = $"The body's protected header of a {what} says it is \"{contentType}\".";
                return false;
            }

            try
            {

                String?  type    = null;
                Int64?   version = null;
                Byte[]?  ticket  = null;
                Int64?   at      = null;
                Byte[]?  nonce   = null;
                String?  evse    = null;
                Byte[]?  start   = null;
                Byte[]?  challenge = null;

                foreach (var (name, value) in CBORValue.Parse(message.Payload).AsMap())
                {

                    if (!name.TryGetText(out var text))
                        continue;

                    switch (text)
                    {
                        case "typ":        type       = value.AsText();   break;
                        case "v":          version    = value.AsInt64();  break;
                        case "ticket":     ticket     = value.AsBytes();  break;
                        case "at":         at         = value.AsInt64();  break;
                        case "nonce":      nonce      = value.AsBytes();  break;
                        case "evse":       evse       = value.AsText();   break;
                        case "start":      start      = value.AsBytes();  break;
                        case "challenge":  challenge  = value.AsBytes();  break;
                    }

                }

                if (type != Type || version != ExpectedVersion)
                {
                    Error = $"It is no {Type} of version {ExpectedVersion}: \"typ\" has to say \"{Type}\" and \"v\" {ExpectedVersion}.";
                    return false;
                }

                if (ExpectedVersion == OfflineVersion && challenge is not { Length: ChallengeLength })
                {
                    Error = $"A {what} of version {OfflineVersion} carries the station's \"challenge\", {ChallengeLength} bytes.";
                    return false;
                }

                if (ticket is not { Length: 32 })
                {
                    Error = $"A {what} names its ticket in \"ticket\": the SHA-256 of the ticket.";
                    return false;
                }

                if (at is null)
                {
                    Error = $"A {what} says when it was made, in \"at\".";
                    return false;
                }

                if (nonce is not { Length: 16 })
                {
                    Error = $"A {what}'s \"nonce\" is 16 random bytes.";
                    return false;
                }

                if (Type == StartType && String.IsNullOrWhiteSpace(evse))
                {
                    Error = "A start request names its EVSE in \"evse\".";
                    return false;
                }

                if (Type == StopType && start is not { Length: 32 })
                {
                    Error = ExpectedVersion == OfflineVersion
                                ? "A stop request names the start it ends in \"start\": the SHA-256 of the start request as it was sent."
                                : "A stop request names the start it ends in \"start\": the SHA-256 of the start as this EMSP countersigned it.";
                    return false;
                }

                Request = new TicketRequest(
                              message,
                              Type,
                              ticket,
                              DateTimeOffset.FromUnixTimeSeconds(at.Value),
                              nonce,
                              Type == StartType ? evse!.Trim() : null,
                              Type == StopType  ? start        : null,
                              ExpectedVersion,
                              ExpectedVersion == OfflineVersion ? challenge : null
                          );

                Error = null;
                return true;

            }
            catch (Exception e) when (e is CBORException or InvalidOperationException or FormatException or OverflowException or ArgumentOutOfRangeException)
            {
                Error = $"It is no {what}: {e.Message}";
                return false;
            }

        }

        #endregion

        #region IsSignedBy(TicketKey)

        /// <summary>
        /// Whether it is signed by the ticket's key, and by nobody else: one
        /// signature, kid "ticket" in its protected header, of the algorithm
        /// of the ticket's key.
        /// </summary>
        public Boolean IsSignedBy(COSEKey TicketKey)

            => Message.Signatures.Count == 1 &&
               TicketAlgorithms.OfCOSEKey(TicketKey) is COSEAlgorithm algorithm &&
               ChargingTicket.KeyIdOf(Message.Signatures[0])?.SequenceEqual(ChargingTicket.TicketKeyId) == true &&
               ChargingTicket.Verifies(TicketKey.ToPublicKey(), Message, Message.Signatures[0], algorithm);

        #endregion

        #region (static) Digest(Bytes)

        /// <summary>How a ticket or a start is named: the SHA-256 of its bytes, as hex, upper case.</summary>
        public static String Digest(Byte[] Bytes)
            => Convert.ToHexString(SHA256.HashData(Bytes));

        #endregion

    }

}
