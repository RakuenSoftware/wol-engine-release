// SPDX-License-Identifier: AGPL-3.0-only
using Godot;
using Wol.Engine.Media;

namespace Wol.Engine.Media;

/// <summary>
/// Plays a movie: the pictures it shows, decoded by the movie itself, and the sound it carries, played through the
/// console's own mixer.
/// <para>
/// The sound is the clock: the picture on the screen is the one the sound has reached, so the two keep step however
/// long the decoder takes. Where the sound does not move — a machine with no sound, or a driver that does not play —
/// the wall's own time stands in for it.
/// </para>
/// </summary>
public partial class MoviePlayer : Control
{
    private IMovie? _movie;
    private AudioStreamPlayer? _sound;
    private TextureRect _picture = null!;
    private ImageTexture? _texture;
    private Image? _image;
    private double _clock;
    private double _soundPosition;
    private double _length;
    private int _shown;
    private bool _pictureOver;

    /// <summary>Whether the movie has played to its end.</summary>
    public bool Finished { get; private set; }

    /// <summary>The number of pictures the player has shown, for checks.</summary>
    public int PicturesShown => _shown;

    /// <summary>The picture's size, once the movie's own header has told it.</summary>
    public Vector2I PictureSize => _texture == null ? Vector2I.Zero : new Vector2I(_texture.GetWidth(), _texture.GetHeight());

    /// <summary>The picture's place on the screen, for checks.</summary>
    public Rect2 PictureRect => _picture.GetGlobalRect();

    /// <summary>The picture as it is on the screen, for checks.</summary>
    public Image? Picture => _image;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        // the console's own picture, shown on a 4:3 screen
        var frame = new AspectRatioContainer
        {
            Ratio = 4f / 3f,
            StretchMode = AspectRatioContainer.StretchModeEnum.Fit,
            AnchorRight = 1,
            AnchorBottom = 1,
        };
        AddChild(frame);
        _picture = new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            MouseFilter = MouseFilterEnum.Ignore,
            AnchorRight = 1,
            AnchorBottom = 1,
        };
        frame.AddChild(_picture);
        _sound = new AudioStreamPlayer { Name = "Sound" };
        AddChild(_sound);
    }

    /// <summary>
    /// Starts the movie. The sound is read whole before the picture starts, so that the two begin together.
    /// </summary>
    public void Start(IMovie movie)
    {
        _movie = movie;
        _length = movie.Sound.Seconds;
        _sound!.Stream = new AudioStreamWav
        {
            Format = AudioStreamWav.FormatEnum.Format16Bits,
            MixRate = movie.Sound.SampleRate,
            Stereo = movie.Sound.Channels == 2,
            Data = movie.Sound.Pcm,
        };
        _sound.Play();
    }

    public override void _Process(double delta)
    {
        if (_movie is null) return;
        // The sound is the clock while it plays and moves. Where it does not move, the wall's own time stands in.
        double position = _sound is { Playing: true } ? _sound.GetPlaybackPosition() : -1.0;
        if (position > _soundPosition)
        {
            _soundPosition = position;
            _clock = position;
        }
        else if (position < 0.0 || _soundPosition <= 0.0) _clock += delta;
        int wanted = (int)(_clock * _movie.FrameRate);
        while (_shown <= wanted)
        {
            if (_movie.TryReadPicture(out var picture) && picture is { } frame)
            {
                _shown++;
                Show(frame);
                continue;
            }
            _pictureOver = true;
            break;
        }
        if (_pictureOver && (_sound is not { Playing: true } || _clock >= _length)) Finished = true;
    }

    public override void _ExitTree()
    {
        _movie?.Dispose();
        _movie = null;
    }

    /// <summary>Puts a decoded picture on the screen.</summary>
    private void Show(MoviePicture picture)
    {
        if (_texture == null || _texture.GetWidth() != picture.Width)
        {
            _image = Image.CreateEmpty(picture.Width, picture.Height, false, Image.Format.Rgb8);
            _texture = ImageTexture.CreateFromImage(_image);
            _picture.Texture = _texture;
        }
        _image!.SetData(picture.Width, picture.Height, false, Image.Format.Rgb8, picture.Rgb);
        _texture.Update(_image);
    }
}
