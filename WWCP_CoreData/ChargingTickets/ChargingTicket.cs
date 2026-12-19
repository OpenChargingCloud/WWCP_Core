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

using System.Diagnostics.CodeAnalysis;

using Org.BouncyCastle.Crypto;

using org.GraphDefined.Vanaheimr.Illias;
using org.GraphDefined.Vanaheimr.COSE;
using org.GraphDefined.Vanaheimr.MetrologicalCBOR;

#endregion

namespace cloud.charging.open.protocols.WWCP.ChargingTickets
{

    /// <summary>
    /// What a charging ticket says - the payload of its COSE_Sign: that
    /// whoever holds the private half of <see cref="Key"/> may charge, between
    /// two moments, within limits, on the word of the EMSP that signed it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A CBOR map with text keys - a certificate of its own kind, in CBOR
    /// rather than ASN.1:
    /// </para>
    /// <code>
    /// {
    ///   "typ":        "ChargingTicket",
    ///   "v":          3,
    ///   "id":         h'16 random bytes',
    ///   "emsp":       "DE*GDF",
    ///   "key":        { 1: 7, 3: -58, -1: h'1344 bytes' },     ; COSE_Key, ML-DSA-44-Ed25519
    ///   "nbf":        1791560000,                              ; seconds since 1970
    ///   "exp":        1791646400,
    ///   "limits":     { "kW": 22, "minutes": 120, "kWh": 40 }, ; each optional
    ///   "conditions": { "current": "AC", "countries": [ "DE" ],
    ///                   "cpos": [ "DE*GEF" ], "evses": [ "DE*GEF*E2*1" ] }  ; each optional
    /// }
    /// </code>
    /// <para>
    /// Version 3 lets the key be of any algorithm the EMSP accepts
    /// (contracts.signatureAlgorithms): an AKP key of ML-DSA-44 and Ed25519
    /// as one composite, or an EC2 key on P-256 - { 1: 2, -1: 1, -2: h'x',
    /// -3: h'y' }, ES256 - where ES256 is accepted. The ticket's own
    /// signature is of the algorithm of its key. Version 2 is the same with
    /// a key on P-256 alone; version 1 is version 2 without "conditions".
    /// This EMSP signs requests of version 1 while its configuration lets it
    /// (contracts.acceptTicketsV1), and starts with every ticket of any
    /// version it signed.
    /// </para>
    /// <para>
    /// Nothing in it says who the driver is: the ticket key is made for this
    /// ticket alone, and the driver's own signature is taken off before the
    /// EMSP signs it.
    /// </para>
    /// <para>
    /// CBOR and COSE (RFC 9052, 9053) are Styx's: what is signed are the
    /// bytes as they came, so how a browser chose to encode a map does not
    /// change what is checked. Written deterministically.
    /// </para>
    /// </remarks>
    /// <param name="Id">Sixteen random bytes, chosen by the driver's browser, unique at this EMSP.</param>
    /// <param name="EMSP">The EMSP it is good with, as its party: "DE*GDF".</param>
    /// <param name="Key">The ticket's public key, as a COSE_Key: of ML-DSA-44-Ed25519 or on P-256 in version 3, on P-256 before.</param>
    /// <param name="NotBefore">From when.</param>
    /// <param name="NotAfter">Until when.</param>
    /// <param name="MaxKW">The most power a charge with it may draw, or null.</param>
    /// <param name="MaxMinutes">The longest a charge with it may take, or null.</param>
    /// <param name="MaxKWh">The most energy a charge with it may take, or null.</param>
    /// <param name="Conditions">Where a charge with it may be made, or null: version 2 and later.</param>
    /// <param name="Version">The version of the payload: 3, 2 with a key on P-256 alone, or 1 without conditions.</param>
    public sealed record ChargingTicket(Byte[]             Id,
                                        String             EMSP,
                                        COSEKey            Key,
                                        DateTimeOffset     NotBefore,
                                        DateTimeOffset     NotAfter,
                                        Decimal?           MaxKW       = null,
                                        UInt32?            MaxMinutes  = null,
                                        Decimal?           MaxKWh      = null,
                                        TicketConditions?  Conditions  = null,
                                        Int32              Version     = ChargingTicket.LatestVersion)
    {

        #region Data

        /// <summary>What "typ" says.</summary>
        public const String  Type          = "ChargingTicket";

        /// <summary>The version of the payload a ticket is written in.</summary>
        public const Int32   LatestVersion  = 3;

        /// <summary>
        /// The first version whose key may be of another algorithm than
        /// ES256.
        /// </summary>
        public const Int32   AgileVersion   = 3;

        /// <summary>The first version, without conditions.</summary>
        public const Int32   FirstVersion   = 1;

        /// <summary>The content type the body's protected header names.</summary>
        public const String  ContentType   = "application/charging-ticket+cbor";

        /// <summary>
        /// The key identifier a ticket's own signature carries: the key in the
        /// payload, which needs no other name.
        /// </summary>
        public static readonly Byte[]  TicketKeyId  = "ticket"u8.ToArray();

        /// <summary>
        /// The body's protected header of a ticket, and of a request for one:
        /// { 3: "application/charging-ticket+cbor" }.
        /// </summary>
        public static COSEHeaders  BodyHeader  { get; } = new ((COSEHeaderLabel.ContentType, CBORValue.FromText(ContentType)));

        /// <summary>How a payload is written: deterministically, RFC 8949, Section 4.2.1.</summary>
        private static readonly CBORWriterOptions  Deterministic  = new () { Deterministic = true };

        #endregion

        #region Properties

        /// <summary>The identifier as hex, upper case.</summary>
        public String  IdText
            => Convert.ToHexString(Id);

        #endregion


        #region Encode()

        /// <summary>
        /// The payload as deterministic CBOR.
        /// </summary>
        public Byte[] Encode()
        {

            var limits   = new List<KeyValuePair<CBORValue, CBORValue>>();

            if (MaxKW      is Decimal kW)       limits.Add(new ("kW",      Number(kW)));
            if (MaxMinutes is UInt32  minutes)  limits.Add(new ("minutes", CBORValue.FromUInt64(minutes)));
            if (MaxKWh     is Decimal kWh)      limits.Add(new ("kWh",     Number(kWh)));

            var payload  = new List<KeyValuePair<CBORValue, CBORValue>> {
                               new ("typ",   Type),
                               new ("v",     (Int64) Version),
                               new ("id",    Id),
                               new ("emsp",  EMSP),
                               new ("key",   Key.ToCBOR()),
                               new ("nbf",   NotBefore.ToUnixTimeSeconds()),
                               new ("exp",   NotAfter. ToUnixTimeSeconds())
                           };

            if (limits.Count > 0)
                payload.Add(new ("limits", CBORValue.FromMap(limits)));

            if (Conditions is { IsEmpty: false } conditions)
            {

                if (Version == FirstVersion)
                    throw new InvalidOperationException($"A charging ticket of version {Version} has no conditions.");

                payload.Add(new ("conditions", conditions.ToCBOR()));

            }

            return CBORValue.FromMap(payload).ToByteArray(Deterministic);

        }

        #endregion

        #region (static) SignatureHeader(Algorithm, KeyId) / KeyIdOf(Signature)

        /// <summary>
        /// The protected header of a signature of the given algorithm by the
        /// given key: { 1: alg, 4: kid } - { 1: -58, ... } for
        /// ML-DSA-44-Ed25519, { 1: -7, ... } for ES256.
        /// </summary>
        public static COSEHeaders SignatureHeader(COSEAlgorithm  Algorithm,
                                                  Byte[]         KeyId)

            => COSEHeaders.Create(Algorithm, KeyId);

        /// <summary>
        /// Whose key a signature names in its protected header - a kid in its
        /// unprotected one is nothing it signed.
        /// </summary>
        public static Byte[]? KeyIdOf(COSESignature Signature)

            => Signature.ProtectedHeader.KeyIdentifier;

        #endregion

        #region (static) Verifies(Key, Message, Signature, Algorithm)

        /// <summary>
        /// Whether a signature of a COSE_Sign is a signature of the given
        /// algorithm - the algorithm of the key - by the given key over its
        /// body and payload. A signature that names another algorithm is not.
        /// </summary>
        public static Boolean Verifies(AsymmetricKeyParameter  Key,
                                       COSESign                Message,
                                       COSESignature           Signature,
                                       COSEAlgorithm           Algorithm)
        {
            try
            {
                return Message.Verify(Signature, Key, out _, ExpectedAlgorithm: Algorithm);
            }
            catch (Exception e) when (e is COSEException or CryptoException or ArgumentException or InvalidCastException)
            {
                return false;
            }
        }

        #endregion

        #region (static) TryDecode(Payload, out Ticket, out Error)

        /// <summary>
        /// A payload as a driver's browser wrote it.
        /// </summary>
        public static Boolean TryDecode(Byte[]                                   Payload,
                                        [NotNullWhen(true)]  out ChargingTicket? Ticket,
                                        [NotNullWhen(false)] out String?         Error)
        {

            Ticket = null;

            try
            {

                String?   type       = null;
                Int64?    version    = null;
                Byte[]?   id         = null;
                String?   emsp       = null;
                COSEKey?  key        = null;
                Int64?    notBefore  = null;
                Int64?    notAfter   = null;
                Decimal?  maxKW      = null;
                UInt32?   maxMinutes = null;
                Decimal?  maxKWh     = null;
                CBORValue? conditionsValue = null;

                foreach (var (name, value) in CBORValue.Parse(Payload).AsMap())
                {

                    if (!name.TryGetText(out var text))
                        continue;

                    switch (text)
                    {

                        case "typ":   type       = value.AsText();   break;
                        case "v":     version    = value.AsInt64();  break;
                        case "id":    id         = value.AsBytes();  break;
                        case "emsp":  emsp       = value.AsText();   break;
                        case "nbf":   notBefore  = value.AsInt64();  break;
                        case "exp":   notAfter   = value.AsInt64();  break;

                        case "key":
                            if (!TryReadKey(value, out key, out Error))
                                return false;
                            break;

                        case "limits":
                            if (!TryReadLimits(value, out maxKW, out maxMinutes, out maxKWh, out Error))
                                return false;
                            break;

                        case "conditions":
                            conditionsValue = value;
                            break;

                    }

                }

                if (type != Type || version is not (>= FirstVersion and <= LatestVersion))
                {
                    Error = $"It is no charging ticket of a version this EMSP knows: \"typ\" has to say \"{Type}\" and \"v\" {LatestVersion} - or one of the versions before, down to {FirstVersion}.";
                    return false;
                }

                if (key is not null && version < AgileVersion && TicketAlgorithms.OfCOSEKey(key) != COSEAlgorithm.ES256)
                {
                    Error = $"A charging ticket of version {version} has a key on P-256: a key of another algorithm is of version {AgileVersion}.";
                    return false;
                }

                TicketConditions? conditions = null;

                if (conditionsValue is CBORValue givenConditions)
                {

                    if (version == FirstVersion)
                    {
                        Error = $"A charging ticket of version {FirstVersion} has no \"conditions\": they are of version {FirstVersion + 1} and later.";
                        return false;
                    }

                    if (!TicketConditions.TryReadCBOR(givenConditions, out conditions, out Error))
                        return false;

                }

                if (id is null || id.Length != 16)
                {
                    Error = "A charging ticket's \"id\" is 16 random bytes.";
                    return false;
                }

                if (String.IsNullOrWhiteSpace(emsp))
                {
                    Error = "A charging ticket names the EMSP it is good with in \"emsp\".";
                    return false;
                }

                if (key is null)
                {
                    Error = "A charging ticket carries its public key in \"key\".";
                    return false;
                }

                if (notBefore is null || notAfter is null)
                {
                    Error = "A charging ticket says from when (\"nbf\") and until when (\"exp\") it is good.";
                    return false;
                }

                Ticket = new ChargingTicket(
                             id,
                             emsp,
                             key,
                             DateTimeOffset.FromUnixTimeSeconds(notBefore.Value),
                             DateTimeOffset.FromUnixTimeSeconds(notAfter. Value),
                             maxKW,
                             maxMinutes,
                             maxKWh,
                             conditions,
                             (Int32) version
                         );

                Error = null;
                return true;

            }
            catch (Exception e) when (e is CBORException or COSEException or InvalidOperationException or FormatException or OverflowException or ArgumentOutOfRangeException)
            {
                Error = $"It is no charging ticket: {e.Message}";
                return false;
            }

        }

        #endregion


        #region (private static) TryReadKey(Value, out Key, out Error)

        /// <summary>
        /// A public key of a known algorithm from a COSE_Key: an AKP key of
        /// ML-DSA-44-Ed25519, or an EC2 key on P-256 checked to be a point on
        /// the curve. Whether the EMSP accepts its algorithm, and whether the
        /// version of the ticket allows it, is decided elsewhere.
        /// </summary>
        private static Boolean TryReadKey(CBORValue                          Value,
                                          [NotNullWhen(true)]  out COSEKey?  Key,
                                          [NotNullWhen(false)] out String?   Error)
        {

            if (!COSEKey.TryParse(Value, out Key, out _) || TicketAlgorithms.OfCOSEKey(Key) is null)
            {
                Key    = null;
                Error  = "The key is no COSE_Key of ML-DSA-44-Ed25519 (kty 7, alg -58, pub of 1344 bytes) or of an elliptic curve key on P-256 (kty 2, crv 1, x and y of 32 bytes).";
                return false;
            }

            if (Key.IsPrivate)
            {
                Key    = null;
                Error  = "The key in a ticket is its public key: the private one stays with whoever holds the ticket.";
                return false;
            }

            if (!Key.TryToPublicKey(out _, out _))
            {
                Key    = null;
                Error  = "The key is no public key of its algorithm: no point on P-256, or no composite key.";
                return false;
            }

            Error = null;
            return true;

        }

        #endregion

        #region (private static) TryReadLimits(...)

        private static Boolean TryReadLimits(CBORValue                          Value,
                                             out Decimal?                       MaxKW,
                                             out UInt32?                        MaxMinutes,
                                             out Decimal?                       MaxKWh,
                                             [NotNullWhen(false)] out String?   Error)
        {

            MaxKW       = null;
            MaxMinutes  = null;
            MaxKWh      = null;

            foreach (var (name, value) in Value.AsMap())
            {
                switch (name.TryGetText(out var text) ? text : null)
                {
                    case "kW":       MaxKW       = ReadNumber(value);                   break;
                    case "minutes":  MaxMinutes  = checked((UInt32) value.AsUInt64());  break;
                    case "kWh":      MaxKWh      = ReadNumber(value);                   break;
                }
            }

            if (MaxKW is <= 0 || MaxKWh is <= 0 || MaxMinutes is 0)
            {
                Error = "A charging ticket's limits are more than nothing: kW, minutes and kWh above 0.";
                return false;
            }

            Error = null;
            return true;

        }

        #endregion

        #region (private static) ReadNumber(Value) / Number(Value)

        /// <summary>
        /// A number, as an integer or a float - JavaScript writes 22 as one and
        /// 22.5 as the other - and a float as the decimal it is written as:
        /// since .NET 11 a cast would make 40.3 the 40.29999999999999715782905696
        /// the double holds.
        /// </summary>
        private static Decimal ReadNumber(CBORValue Value)

            => Value.Kind switch {
                   CBORValueKind.UnsignedInteger or CBORValueKind.NegativeInteger                     => Value.AsInt64(),
                   CBORValueKind.HalfFloat or CBORValueKind.SingleFloat or CBORValueKind.DoubleFloat  => Value.AsDouble().AsDecimal(),
                   _                                                                                  => throw new FormatException("A limit is a number.")
               };

        /// <summary>A number as JavaScript writes it: whole as an integer, else as the shortest float that keeps it.</summary>
        private static CBORValue Number(Decimal Value)

            => Value == Decimal.Truncate(Value)
                   ? CBORValue.FromInt64((Int64) Value)
                   : CBORValue.FromDouble((Double) Value);

        #endregion

    }

}
