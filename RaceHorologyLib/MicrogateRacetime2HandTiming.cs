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

using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Text;
using System.Threading;

namespace RaceHorologyLib
{
  /// <summary>
  /// Reads hand times stored on a Microgate Racetime 2 (e.g. recorded in "PC ON-LINE" mode without a PC attached).
  ///
  /// The Racetime 2 cannot be asked for its data by the PC; the transmission has to be started on the device
  /// ("Data transmission"). The device then sends the stored data in the ASCII off-line format
  /// (Racetime2 user manual, appendix B: STX header, 29 character records, ETX + checksum).
  /// Lines in the on-line format (e.g. sent via "Repeat") are accepted as well.
  ///
  /// Every time event (info '0') is taken as hand time, regardless of the channel: a Racetime 2 used for hand timing
  /// records exactly one measuring point (start or finish).
  /// </summary>
  public class MicrogateRacetime2HandTiming : IHandTiming
  {
    public static readonly int[] SupportedBitRates = { 1200, 2400, 4800, 9600 };

    const char STX = '\u0002';
    const char ETX = '\u0003';

    private readonly string _serialPortName;
    private readonly int _bitRate;
    private SerialPort _serialPort;

    public MicrogateRacetime2HandTiming(string serialPortName, int bitRate)
    {
      _serialPortName = serialPortName;
      _bitRate = bitRate;
    }

    /// <summary>Time to wait for the user to start the transmission on the device.</summary>
    public TimeSpan WaitForTransmissionTimeout { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>Silence after which a transmission is considered to be finished (if no ETX is received).</summary>
    public TimeSpan EndOfTransmissionTimeout { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Read timeout of the serial port; determines how fast a cancellation takes effect.</summary>
    public static readonly TimeSpan ReadPollInterval = TimeSpan.FromMilliseconds(250);


    public void Connect()
    {
      _serialPort = new SerialPort(_serialPortName, _bitRate, Parity.None, 8, StopBits.One);
      _serialPort.Handshake = Handshake.RequestToSend;
      _serialPort.ReadTimeout = (int)ReadPollInterval.TotalMilliseconds;
      _serialPort.Open();
    }

    public void Disconnect()
    {
      if (_serialPort != null)
      {
        _serialPort.Close();
        _serialPort.Dispose();
        _serialPort = null;
      }
    }


    public void StartGetTimingData()
    {
      // Nothing to send, the transmission is started on the device
      _serialPort.DiscardInBuffer();
    }


    public IEnumerable<TimingData> TimingData()
    {
      return TimingData(CancellationToken.None);
    }

    public IEnumerable<TimingData> TimingData(CancellationToken cancellationToken)
    {
      reportProgress("Datenübertragung am Racetime 2 starten ...");

      var data = ReadTransmission(() => _serialPort.ReadChar(), WaitForTransmissionTimeout, EndOfTransmissionTimeout, cancellationToken);
      foreach (var td in ParseTransmission(data))
      {
        reportProgress(td.Time.ToString());
        yield return td;
      }

      reportFinal();
    }


    /// <summary>
    /// Returns the received characters until the transmission is finished (no data for endOfTransmissionTimeout)
    /// or cancelled. readChar has to throw a TimeoutException if no character arrives within ReadPollInterval.
    /// </summary>
    public static IEnumerable<char> ReadTransmission(Func<int> readChar, TimeSpan waitForTransmissionTimeout, TimeSpan endOfTransmissionTimeout, CancellationToken cancellationToken)
    {
      DateTime waitUntil = DateTime.UtcNow + waitForTransmissionTimeout;
      DateTime? lastReceived = null;

      while (!cancellationToken.IsCancellationRequested)
      {
        int c;
        try
        {
          c = readChar();
        }
        catch (TimeoutException)
        {
          if (lastReceived != null)
          {
            if (DateTime.UtcNow - lastReceived >= endOfTransmissionTimeout)
              yield break; // transmission finished
          }
          else if (DateTime.UtcNow >= waitUntil)
            throw new TimeoutException("Keine Daten vom Racetime 2 empfangen.");

          continue;
        }

        lastReceived = DateTime.UtcNow;
        yield return (char)c;
      }
    }


    /// <summary>
    /// Extracts the hand times out of the raw data sent by the Racetime 2.
    /// </summary>
    public static IEnumerable<TimingData> ParseTransmission(IEnumerable<char> data)
    {
      var parser = new MicrogateV1LineParser();

      foreach (var line in SplitIntoLines(data))
      {
        TimingData td = ParseLine(parser, line);
        if (td != null)
          yield return td;
      }
    }


    /// <summary>
    /// Splits the raw data into lines (terminated by CR). Stops at ETX, the checksum following ETX is ignored.
    /// </summary>
    public static IEnumerable<string> SplitIntoLines(IEnumerable<char> data)
    {
      var line = new StringBuilder();
      foreach (char c in data)
      {
        if (c == ETX)
          yield break;

        if (c == '\r')
        {
          yield return line.ToString();
          line.Clear();
        }
        else if (c != '\n')
          line.Append(c);
      }

      if (line.Length > 0)
        yield return line.ToString();
    }


    private static TimingData ParseLine(MicrogateV1LineParser parser, string line)
    {
      if (line.Length == 0 || line[0] == STX) // empty or header line
        return null;

      try
      {
        parser.Parse(line);
      }
      catch (Exception)
      {
        return null;
      }

      // Only time events (time of day); net times, annulled or skipped events, control times, ... are ignored
      if (parser.TimingData == null || parser.TimingData.Flag != '0')
        return null;

      return new TimingData { Time = parser.TimingData.Time };
    }


    #region IHasProgress implementation

    IProgress<StdProgress> _progress;

    public void DoProgressReport(IProgress<StdProgress> progress)
    {
      _progress = progress;
    }

    private void reportProgress(string current)
    {
      _progress?.Report(new StdProgress { CurrentStatus = current });
    }

    private void reportFinal()
    {
      _progress?.Report(new StdProgress { Finished = true });
    }

    #endregion


    #region IDispose

    private bool disposedValue;
    protected virtual void Dispose(bool disposing)
    {
      if (!disposedValue)
      {
        if (disposing)
        {
          reportFinal();
          Disconnect();
        }

        disposedValue = true;
      }
    }

    public void Dispose()
    {
      Dispose(disposing: true);
      GC.SuppressFinalize(this);
    }

    #endregion
  }
}
