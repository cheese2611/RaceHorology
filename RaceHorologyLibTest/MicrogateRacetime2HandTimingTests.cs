/*
 *  Copyright (C) 2019 - 2026 by Sven Flossmann & Co-Authors (CREDITS.TXT)
 *
 *  This file is part of Race Horology.
 *
 *  Race Horology is free software: you can redistribute it and/or modify
 *  it under the terms of the GNU Affero General Public License as published by
 *  the Free Software Foundation, either version 3 of the License, or
 *  any later version.
 *
 *  Race Horology is distributed in the hope that it will be useful,
 *  but WITHOUT ANY WARRANTY; without even the implied warranty of
 *  MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 *  GNU Affero General Public License for more details.
 *
 *  You should have received a copy of the GNU Affero General Public License
 *  along with Race Horology.  If not, see <http://www.gnu.org/licenses/>.
 *
 *  Diese Datei ist Teil von Race Horology.
 *
 *  Race Horology ist Freie Software: Sie können es unter den Bedingungen
 *  der GNU Affero General Public License, wie von der Free Software Foundation,
 *  Version 3 der Lizenz oder (nach Ihrer Wahl) jeder neueren
 *  veröffentlichten Version, weiter verteilen und/oder modifizieren.
 *
 *  Race Horology wird in der Hoffnung, dass es nützlich sein wird, aber
 *  OHNE JEDE GEWÄHRLEISTUNG, bereitgestellt; sogar ohne die implizite
 *  Gewährleistung der MARKTFÄHIGKEIT oder EIGNUNG FÜR EINEN BESTIMMTEN ZWECK.
 *  Siehe die GNU Affero General Public License für weitere Details.
 *
 *  Sie sollten eine Kopie der GNU Affero General Public License zusammen mit diesem
 *  Programm erhalten haben. Wenn nicht, siehe <https://www.gnu.org/licenses/>.
 *
 */

using Microsoft.VisualStudio.TestTools.UnitTesting;
using RaceHorologyLib;
using System;
using System.Linq;

namespace RaceHorologyLibTest
{
  [TestClass]
  public class MicrogateRacetime2HandTimingTests
  {
    public TestContext TestContext { get; set; }


    /// <summary>
    /// Data transmission started on the device: ASCII off-line format (header, 29 character records, ETX + checksum)
    /// </summary>
    [TestMethod]
    public void ParseTransmission_OfflineFormat()
    {
      string data =
        "\u0002R2        \r" +
        "000100010012552550M 123456789\r" +   // time event, finish channel
        "000200020010000000M 093015120\r" +   // time event, start channel
        "000300020012552551M 000112340\r" +   // run net time
        "00040003001255255aM 123500000\r" +   // annulled
        "00050003001255255ZM 123600000\r" +   // control time
        "\u0003X" +                           // end of transmission + checksum
        "000600040012552550M 130000000\r";    // after ETX, must be ignored

      var times = MicrogateRacetime2HandTiming.ParseTransmission(data).Select(t => t.Time).ToList();

      CollectionAssert.AreEqual(
        new TimeSpan?[] { new TimeSpan(0, 12, 34, 56, 789), new TimeSpan(0, 9, 30, 15, 120) },
        times);
    }


    /// <summary>
    /// Data sent in the on-line format (e.g. via "Repeat"), no ETX
    /// </summary>
    [TestMethod]
    public void ParseTransmission_OnlineFormat()
    {
      string data =
        "0010 00010:11:12.345  \r" +   // time event
        "  1  255      52.123  \r" +   // net time
        "002a 25510:11:13.000  \r" +   // annulled
        "0030 25510:12:14.500  \r";    // time event

      var times = MicrogateRacetime2HandTiming.ParseTransmission(data).Select(t => t.Time).ToList();

      CollectionAssert.AreEqual(
        new TimeSpan?[] { new TimeSpan(0, 10, 11, 12, 345), new TimeSpan(0, 10, 12, 14, 500) },
        times);
    }


    /// <summary>
    /// Simulates the serial port: returns the given characters, then throws TimeoutException like SerialPort.ReadChar().
    /// onTimeout is called on every timeout (e.g. to cancel).
    /// </summary>
    static Func<int> fakeReadChar(string data, Action<int> onTimeout = null)
    {
      int pos = 0;
      int timeouts = 0;
      return () =>
      {
        if (pos < data.Length)
          return data[pos++];

        System.Threading.Thread.Sleep(10);
        onTimeout?.Invoke(++timeouts);
        throw new TimeoutException();
      };
    }

    [TestMethod]
    public void ReadTransmission_CancelWhileWaiting()
    {
      var cts = new System.Threading.CancellationTokenSource();
      var readChar = fakeReadChar("", n => { if (n == 3) cts.Cancel(); });

      var data = MicrogateRacetime2HandTiming.ReadTransmission(readChar, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1), cts.Token);

      Assert.AreEqual("", new string(data.ToArray()));
    }

    [TestMethod]
    public void ReadTransmission_CancelKeepsReceivedData()
    {
      var cts = new System.Threading.CancellationTokenSource();
      var readChar = fakeReadChar("AB", n => cts.Cancel());

      var data = MicrogateRacetime2HandTiming.ReadTransmission(readChar, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1), cts.Token);

      Assert.AreEqual("AB", new string(data.ToArray()));
    }

    [TestMethod]
    public void ReadTransmission_EndsAfterSilence()
    {
      var data = MicrogateRacetime2HandTiming.ReadTransmission(fakeReadChar("AB"), TimeSpan.FromMinutes(1), TimeSpan.FromMilliseconds(50), System.Threading.CancellationToken.None);

      Assert.AreEqual("AB", new string(data.ToArray()));
    }

    [TestMethod]
    public void ReadTransmission_NoData()
    {
      var data = MicrogateRacetime2HandTiming.ReadTransmission(fakeReadChar(""), TimeSpan.FromMilliseconds(50), TimeSpan.FromMinutes(1), System.Threading.CancellationToken.None);

      Assert.ThrowsException<TimeoutException>(() => data.ToArray());
    }


    [TestMethod, TestCategory("HardwareDependent")]
    public void RetrieveTimingData()
    {
      string comport = "COM1";

      using (var racetime = new MicrogateRacetime2HandTiming(comport, 2400))
      {
        var progress = new Progress<StdProgress>();
        racetime.DoProgressReport(progress);

        racetime.Connect();
        racetime.StartGetTimingData();

        foreach (var t in racetime.TimingData())
          TestContext.WriteLine(t.Time.ToString());
      }
    }
  }
}
