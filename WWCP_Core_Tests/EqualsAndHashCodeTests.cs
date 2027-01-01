/*
 * Copyright (c) 2014-2027 GraphDefined GmbH <achim.friedland@graphdefined.com>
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

using org.GraphDefined.Vanaheimr.Aegir;
using org.GraphDefined.Vanaheimr.Illias;
using org.GraphDefined.Vanaheimr.MetrologicalCBOR;

#endregion

namespace cloud.charging.open.protocols.WWCP.UnitTests
{

    /// <summary>
    /// Equal objects have equal hash codes, and different ones do not all
    /// share the same one.
    /// </summary>
    /// <remarks>
    /// The last optional part of a hash code was combined as
    /// "^ x?.GetHashCode() ?? 0", and "??" binds after "^": a missing part
    /// made the whole combination null, and the hash code 0. And a hash code
    /// may only combine what Equals(...) compares.
    /// </remarks>
    [TestFixture]
    public static class EqualsAndHashCodeTests
    {

        #region AuthenticationTokensWithoutATypeDoNotShareOneHashCode()

        [Test]
        public static void AuthenticationTokensWithoutATypeDoNotShareOneHashCode()

            => AssertOwnHashCodes(
                   number => AuthenticationToken.Parse($"1234567{number}")
               );

        #endregion

        #region AdditionalGeoLocationsWithoutANameDoNotShareOneHashCode()

        [Test]
        public static void AdditionalGeoLocationsWithoutANameDoNotShareOneHashCode()

            => AssertOwnHashCodes(
                   number => new AdditionalGeoLocation(GeoCoordinate.Parse(10, number))
               );

        #endregion

        #region AdditionalGeoLocationsWithAnEmptyAndWithoutANameHaveEqualHashCodes()

        [Test]
        public static void AdditionalGeoLocationsWithAnEmptyAndWithoutANameHaveEqualHashCodes()

            => AssertEqualWithEqualHashCodes(
                   new AdditionalGeoLocation(GeoCoordinate.Parse(10, 20)),
                   new AdditionalGeoLocation(GeoCoordinate.Parse(10, 20), I18NString.Empty)
               );

        #endregion

        #region ChargingCablesWithoutALossCompensationDoNotShareOneHashCode()

        [Test]
        public static void ChargingCablesWithoutALossCompensationDoNotShareOneHashCode()

            => AssertOwnHashCodes(
                   number => new ChargingCable(Meter.Parse($"{number}"), Ohm.Parse("5"))
               );

        #endregion

        #region ChargingCablesWithAnotherLossCompensationAreEqualToEqualsAndHaveEqualHashCodes()

        [Test]
        public static void ChargingCablesWithAnotherLossCompensationAreEqualToEqualsAndHaveEqualHashCodes()

            => AssertEqualWithEqualHashCodes(
                   new ChargingCable(Meter.Parse("3"), Ohm.Parse("5"), "A", 1),
                   new ChargingCable(Meter.Parse("3"), Ohm.Parse("5"), "B", 2)
               );

        #endregion


        #region (private static) AssertEqualWithEqualHashCodes(One, Other)

        /// <summary>
        /// The given two objects are equal, and thus have the same hash code.
        /// </summary>
        private static void AssertEqualWithEqualHashCodes<T>(T One, T Other)
            where T : notnull
        {

            Assert.That(Other,               Is.EqualTo(One),
                        $"The two objects of {typeof(T).Name} are expected to be equal.");

            Assert.That(Other.GetHashCode(), Is.EqualTo(One.GetHashCode()),
                        $"Two equal objects of {typeof(T).Name} have different hash codes.");

        }

        #endregion

        #region (private static) AssertOwnHashCodes(Make)

        /// <summary>
        /// Three objects made from 1, 2 and 3 have three hash codes, and the
        /// one made from 1 again has the hash code of the first.
        /// </summary>
        private static void AssertOwnHashCodes<T>(Func<Int32, T> Make)
            where T : notnull
        {

            var hashCodes = new[] { 1, 2, 3 }.Select(number => Make(number).GetHashCode()).ToArray();

            Assert.That(hashCodes.Distinct().Count(), Is.EqualTo(3),
                        $"Three different objects of {typeof(T).Name} share a hash code: {String.Join(", ", hashCodes)}");

            Assert.That(Make(1).GetHashCode(),        Is.EqualTo(hashCodes[0]),
                        $"Two equal objects of {typeof(T).Name} have different hash codes.");

        }

        #endregion

    }

}
