using System;
using IronFlow.Net;

public static class Program
{
    static int fails = 0;

    static void Check(bool ok, string what)
    {
        Console.WriteLine((ok ? "PASS  " : "FAIL  ") + what);
        if (!ok) fails++;
    }

    public static int Main()
    {
        var snap = new SnapshotMessage { Tick = 1234, ServerTime = 12.345f, AckedTick = 777 };
        for (int i = 0; i < 3; i++)
        {
            snap.Units.Add(new UnitSnapshot
            {
                Id = 10 + i,
                X = NetProtocol.QuantizePosition(1.234f + i),
                Y = NetProtocol.QuantizePosition(-5.678f),
                Z = NetProtocol.QuantizePosition(9.01f),
                Yaw01 = NetProtocol.QuantizeAngle(2.5f - i),
                Pitch01 = NetProtocol.QuantizeAngle(-0.7f),
                State = 0,
                Health01 = NetProtocol.QuantizeHealth01(0.75f),
                Armor01 = NetProtocol.QuantizeHealth01(0.5f),
                Flags = UnitFlags.Crouching | UnitFlags.CarryingBomb,
                TeamByte = 2,
            });
        }

        byte[] packet = NetPacket.Create(NetPacketKind.Snapshot, snap.Pack());
        Check(NetPacket.TryParse(packet, packet.Length, out var kind, out var body), "packet header parses");
        Check(kind == NetPacketKind.Snapshot, "packet kind is Snapshot");

        var back = new SnapshotMessage();
        Check(back.Unpack(body, body.Length), "snapshot unpacks");
        Check(back.Tick == 1234, "tick preserved");
        Check(back.AckedTick == 777, "ackedTick preserved");
        Check(Math.Abs(back.ServerTime - 12.345f) < 0.002f, "serverTime preserved");
        Check(back.Units.Count == 3, "unit count preserved");

        var u0 = back.Units[0];
        Check(Math.Abs(u0.Position.X - 1.23f) < 0.006f, "x quantized ~1.23 got " + u0.Position.X.ToString("F3"));
        Check(Math.Abs(u0.Position.Y - -5.68f) < 0.006f, "y quantized ~-5.68 got " + u0.Position.Y.ToString("F3"));
        Check(u0.UnitFlags == (UnitFlags.Crouching | UnitFlags.CarryingBomb), "flags preserved");
        Check(u0.Team == IronFlow.Core.Team.Blue, "team preserved");
        Check(Math.Abs(NetProtocol.NormalizeAngle(u0.Yaw - 2.5f)) < 0.001f, "yaw round-trips");

        ushort q = NetProtocol.QuantizeAngle(MathF.PI);
        float yw = NetProtocol.DenormalizeAngle(q);
        Check(Math.Abs(NetProtocol.NormalizeAngle(yw - MathF.PI)) < 0.001f, "pi round-trips");
        ushort qneg = NetProtocol.QuantizeAngle(-3.0f);
        Check(Math.Abs(NetProtocol.NormalizeAngle(NetProtocol.DenormalizeAngle(qneg) - -3.0f)) < 0.001f,
            "negative angle round-trips");

        byte[] bad = (byte[])packet.Clone();
        bad[2] = 0xFF;
        bad[3] = 0xFF;
        Check(!NetPacket.TryParse(bad, bad.Length, out _, out _), "version mismatch rejected");

        try
        {
            var t2 = new SnapshotMessage();
            Check(!t2.Unpack(body, 5), "truncated snapshot returns false");
        }
        catch (Exception ex)
        {
            Check(false, "truncated snapshot threw " + ex.GetType().Name);
        }

        var inMsg = new InputMessage
        {
            Seq = 4242,
            AckedSeq = 4200,
            WishDirection = new Godot.Vector2(0.5f, -1f),
            Yaw = 1.0f,
            Pitch = -0.25f,
            Buttons = InputButtons.Attack | InputButtons.Jump,
            WeaponSlot = 2,
        };
        byte[] ip = NetPacket.Create(NetPacketKind.Input, inMsg.Pack());
        Check(NetPacket.TryParse(ip, ip.Length, out _, out var ibody), "input packet parses");
        var inBack = new InputMessage();
        Check(inBack.Unpack(ibody, ibody.Length), "input unpacks");
        Check(inBack.Seq == 4242 && inBack.AckedSeq == 4200, "input seq preserved");
        Check(Math.Abs(inBack.WishDirection.X - 0.5f) < 0.001f, "wish.X preserved");
        Check(inBack.Buttons == (InputButtons.Attack | InputButtons.Jump), "buttons preserved");
        Check(inBack.WeaponSlot == 2, "weapon slot preserved");
        Check(inBack.IsNewCommand, "IsNewCommand true");

        CheckEventRoundTrip(GameEventKind.Shot);
        CheckEventRoundTrip(GameEventKind.HitConfirm);
        CheckEventRoundTrip(GameEventKind.HitDeny);
        CheckEventRoundTrip(GameEventKind.Kill);
        CheckEventRoundTrip(GameEventKind.Plant);
        CheckEventRoundTrip(GameEventKind.Defuse);
        CheckEventRoundTrip(GameEventKind.RoundStart);
        CheckEventRoundTrip(GameEventKind.RoundEnd);
        CheckEventRoundTrip(GameEventKind.MatchEnd);
        CheckEventRoundTrip(GameEventKind.Spawn);
        CheckEventRoundTrip(GameEventKind.Respawn);
        CheckEventRoundTrip(GameEventKind.Score);
        CheckEventRoundTrip(GameEventKind.MatchState);

        var cs = new ClockSyncMessage { ClientSendTime = 1234.5678901, IsPong = true, PeerTime = 1234.6 };
        byte[] cp = NetPacket.Create(NetPacketKind.Pong, cs.Pack());
        Check(NetPacket.TryParse(cp, cp.Length, out _, out var cbody), "clock packet parses");
        var csBack = new ClockSyncMessage();
        Check(csBack.Unpack(cbody, cbody.Length), "clock unpacks");
        Check(csBack.IsPong && Math.Abs(csBack.ClientSendTime - 1234.5678901) < 1e-6, "clock precision kept");

        var hs = new NetHandshakeMessage { PlayerName = "Tester", RequestedTeam = IronFlow.Core.Team.Red };
        byte[] hp = NetPacket.Create(NetPacketKind.Hello, hs.Pack());
        Check(NetPacket.TryParse(hp, hp.Length, out _, out var hbody), "hello packet parses");
        var hsBack = new NetHandshakeMessage();
        Check(hsBack.Unpack(hbody, hbody.Length), "hello unpacks");
        Check(hsBack.PlayerName == "Tester", "name preserved");

        Console.WriteLine();
        Console.WriteLine(fails == 0 ? "ALL WIRE TESTS PASSED" : (fails + " FAILURES"));
        return fails == 0 ? 0 : 1;
    }

    static void CheckEventRoundTrip(GameEventKind k)
    {
        var e = new EventMessage
        {
            Kind = k,
            Tick = 55,
            ServerTime = 3.5f,
            ActorId = 7,
            Origin = new Godot.Vector3(1f, 2f, 3f),
            Direction = new Godot.Vector3(0f, 0f, 1f),
            WeaponId = "rifle_ak",
            PenetrationCount = 2,
            Headshot = true,
            Penetrated = true,
            VictimId = 9,
            Bone = IronFlow.Combat.HitBone.Head,
            RawDamage = 42.5f,
            Distance = 12.25f,
            Point = new Godot.Vector3(4f, 5f, 6f),
            DenyReason = HitDenyReason.Missed,
            SiteId = "A",
            ObjectiveProgress01 = 0.4f,
            DefuseKit = 1,
            ActorTeam = IronFlow.Core.Team.Red,
            VictimTeam = IronFlow.Core.Team.Blue,
            ScoreRed = 3,
            ScoreBlue = 5,
            RoundNumber = 2,
            MatchTimeRemaining = 90f,
            MatchPhaseText = "Live",
            EndReason = RoundEndReason.Elimination,
            SpawnYaw = 1.25f,
            SlotNumber = 4,
        };
        byte[] p = NetPacket.Create(NetPacketKind.Event, e.Pack());
        if (!NetPacket.TryParse(p, p.Length, out _, out var body))
        {
            Check(false, k + ": packet fails");
            return;
        }
        var b = new EventMessage();
        if (!b.Unpack(body, body.Length))
        {
            Check(false, k + ": unpack fails");
            return;
        }
        bool ok = b.Kind == k && b.Tick == 55 && b.ActorId == 7 && b.VictimId == 9
                  && b.WeaponId == "rifle_ak" && b.ScoreRed == 3 && b.ScoreBlue == 5
                  && b.Headshot == e.Headshot && b.SiteId == "A" && b.SlotNumber == 4
                  && Math.Abs(b.RawDamage - 42.5f) < 1e-4f
                  && Math.Abs(b.Distance - 12.25f) < 1e-4f;
        Check(ok, k + ": round-trips");
    }
}