namespace RigCommander.Abstractions;

public interface IAttenuatorRadio
{
    bool GetAttenuator();
    void SetAttenuator(bool enabled);
}
