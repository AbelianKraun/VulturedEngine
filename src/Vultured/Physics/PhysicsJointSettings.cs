namespace Vultured.Physics;

/// <summary>How a D6 joint treats one axis.</summary>
public enum JointMotion { Locked = 0, Limited = 1, Free = 2 }

/// <summary>Targets a D6 drive can pull toward. <c>Slerp</c> drives twist and swing together.</summary>
public enum D6Drive { X = 0, Y = 1, Z = 2, Swing = 3, Twist = 4, Slerp = 5 }
