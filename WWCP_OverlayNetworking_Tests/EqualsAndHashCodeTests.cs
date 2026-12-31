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

#endregion

namespace cloud.charging.open.protocols.WWCP.OverlayNetworking.tests
{

    /// <summary>
    /// Equal results have equal hash codes, and different ones do not all
    /// share the same one.
    /// </summary>
    [TestFixture]
    public static class EqualsAndHashCodeTests
    {

        #region ResultsWithoutADescriptionDoNotShareOneHashCode()

        [Test]
        public static void ResultsWithoutADescriptionDoNotShareOneHashCode()

            => AssertOwnHashCodes(
                   number => number switch {
                                 1  => Result.OK(),
                                 2  => Result.GenericError(),
                                 _  => Result.Server()
                             }
               );

        #endregion

        #region ResultsWhoseDescriptionsDifferInCaseHaveEqualHashCodes()

        [Test]
        [SetCulture("tr-TR")]
        public static void ResultsWhoseDescriptionsDifferInCaseHaveEqualHashCodes()

            => AssertEqualWithEqualHashCodes(
                   Result.OK("INVALID"),
                   Result.OK("invalid")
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
