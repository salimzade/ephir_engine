using System.Numerics;
using Ephir;
using Ephir.Scenes;

namespace Ephir.TinySwords;

public enum Phase { Waiting, Break, Fight, Won, Lost }

/// <summary>Sends the goblins in waves, counts the gold, and decides who won.</summary>
[ComponentMenu("Tiny Swords/Wave Director")]
public sealed class WaveDirector : Component
{
    [Tooltip("One line per wave, one letter per goblin: T torch, D dynamite thrower, B barrel.")]
    public List<string> Waves = ["TTT"];
    [Tooltip("Goblins come out of these in turn.")] public List<Entity?> Camps = [];
    [Range(0.1f, 10f), Tooltip("Seconds between two goblins.")] public float Gap = 0.9f;
    [Range(0f, 60f)] public float FirstBreak = 12f;
    [Range(0f, 60f)] public float Break = 12f;
    [Tooltip("Health the castle gets back after each wave.")] public float Repairs = 60f;
    public int StartGold = 50;
    public Prefab? Torch = new("Prefabs/Torch.prefab");
    public Prefab? Thrower = new("Prefabs/Thrower.prefab");
    public Prefab? Barrel = new("Prefabs/Barrel.prefab");

    int _sent;
    float _timer;

    public Phase Phase { get; private set; }
    /// <summary>The current wave, from 1.</summary>
    public int Wave { get; private set; }
    public int Gold { get; private set; }
    public float TimeToWave => Phase == Phase.Break ? _timer : 0;
    public int GoblinsLeft => Phase == Phase.Fight ? Waves[Wave - 1].Length - _sent + Scene.FindComponents<Goblin>().Count() : 0;

    /// <summary>Something for the big ribbon.</summary>
    public event Action<string>? Announce;

    protected override void Start()
    {
        Gold = StartGold;
        if (Scene.FindComponent<Castle>() is { } castle) castle.Fell += () => End(Phase.Lost);
    }

    /// <summary>The player pressed Play.</summary>
    public void Begin()
    {
        if (Phase != Phase.Waiting) return;
        (Phase, _timer) = (Phase.Break, FirstBreak);
        Announce?.Invoke("Defend the castle!");
    }

    public void Earn(int gold) => Gold += gold;

    public bool Spend(int gold)
    {
        if (gold > Gold) return false;
        Gold -= gold;
        return true;
    }

    protected override void Update(GameTime time)
    {
        _timer -= time.DeltaTime;
        if (Phase == Phase.Break)
        {
            if (Input.Action("NextWave").Pressed && time.DeltaTime > 0) _timer = 0;
            if (_timer > 0) return;
            Wave++;
            (Phase, _sent, _timer) = (Phase.Fight, 0, 0);
            PlaySound("Sounds/horn.wav", 0.7f, 0, spatial: false);
            Announce?.Invoke(Wave == Waves.Count ? "The last wave!" : $"Wave {Wave}");
        }
        else if (Phase == Phase.Fight)
        {
            var wave = Waves[Wave - 1];
            if (_sent < wave.Length)
            {
                if (_timer > 0) return;
                Send(wave[_sent]);
                _sent++;
                _timer = Gap;
            }
            else if (Scene.FindComponent<Goblin>() is null)
            {
                if (Wave == Waves.Count) End(Phase.Won);
                else
                {
                    (Phase, _timer) = (Phase.Break, Break);
                    Scene.FindComponent<Castle>()?.Repair(Repairs);
                    Announce?.Invoke("Wave cleared!");
                }
            }
        }
    }

    void Send(char letter)
    {
        var prefab = letter switch { 'D' => Thrower, 'B' => Barrel, _ => Torch };
        var camps = Camps.Where(c => c is not null).ToArray();
        if (prefab is null || camps.Length == 0) return;
        var offset = new Vector2(Random.Shared.NextSingle() - 0.5f, Random.Shared.NextSingle() - 0.5f) * 0.8f;
        Instantiate(prefab, Flat.At(camps[_sent % camps.Length]!.Transform.Position.Xy() + offset));
    }

    void End(Phase result)
    {
        if (Phase is Phase.Won or Phase.Lost) return;
        Phase = result;
        PlaySound(result == Phase.Won ? "Sounds/victory.wav" : "Sounds/defeat.wav", 0.8f, 0, spatial: false);
    }
}
