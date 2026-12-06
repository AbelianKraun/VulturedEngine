// C ABI over NVIDIA PhysX Vehicle2 (engine drive) for Vultured's VehicleBackend.PhysX.
// tools/build-physx.ps1 copies this file into the MagicPhysX clone; build.rs (see 0001-vehicle2.patch) compiles it with
// the physxvehicle2 sources of physx-sys and exports the engine_vehicle_* functions from libmagicphysx.dll.
//
// One EngineVehicle drives one existing PxRigidDynamic (the chassis the C# side created). The C# side maps its
// VehicleDescription to EvParams/EvWheelParams (see PhysXVehicleSimulation.cs) and calls engine_vehicle_step before every
// PxScene::simulate. The update runs the same sequence as the PhysX engine-drive snippet:
//   actor begin -> commands/autobox/gearbox -> differential -> actuation -> road geometry raycasts
//   -> substeps of (suspension, tyres, engine drivetrain, rigid body) -> wheel angles -> PhysX constraints -> actor end.
// It is written out here instead of using the PxVehicle*Component classes, whose 5.1.3 versions index some per-wheel
// arrays by axle order (brake and steer responses, road geometry in the tyre component).
//
// Frame: Vultured's chassis space, +Y up, forward -Z, right +X, so lng = -Z, lat = -X (left), vrt = +Y.

// Not PxPhysicsAPI.h: it pulls in the legacy vehicle SDK, whose names clash with vehicle2's under `using namespace`.
#include "PxPhysics.h"
#include "PxScene.h"
#include "PxRigidDynamic.h"
#include "PxShape.h"
#include "PxMaterial.h"
#include "PxQueryFiltering.h"
#include "foundation/PxFoundation.h"
#include "foundation/PxAllocatorCallback.h"
#include "vehicle2/PxVehicleAPI.h"

#include <new>

using namespace physx;
using namespace physx::vehicle2;

#define EV_EXPORT extern "C" __declspec(dllexport)

namespace
{
const PxU32 kMaxWheels = 16;
const PxU32 kMaxAntiRoll = 8;
const PxU32 kAbiVersion = 1;
const PxReal kStickyDamping = 1000.0f; // per second

} // namespace

// ---- ABI structs: mirrored by PhysXVehicleNative.cs; engine_vehicle_abi reports their sizes so a mismatch is caught. ----

struct EvWheelParams
{
	float mount[3];          // top of the strut in actor (chassis) space
	float restLength;        // mount to wheel centre with the spring unloaded (full droop)
	float travel;            // how far the wheel rises from full droop to the bump stop
	float radius;
	float halfWidth;
	float mass;
	float moi;
	float stiffness;         // N/m
	float latStiffX;         // normalised load where lateral stiffness stops growing (Michigan model)
	float latStiffYPerLoad;  // lateral stiffness per newton of rest load (N/rad per N)
	float longStiffPerLoad;  // longitudinal stiffness per newton of rest load (N per unit slip per N)
	float frictionVsSlip[6]; // (slip, friction multiplier) x 3
};

struct EvParams
{
	PxU32 wheelCount;
	PxU32 antiRollCount;
	PxU32 antiRollWheel0[kMaxAntiRoll];
	PxU32 antiRollWheel1[kMaxAntiRoll];
	float antiRollStiffness[kMaxAntiRoll];

	PxU32 torqueCurveCount;
	float torqueCurveX[8]; // engine speed / maxOmega
	float torqueCurveY[8]; // torque / peakTorque
	float peakTorque;
	float engineMoi;
	float idleOmega;
	float maxOmega;
	float dampingFullThrottle;
	float dampingZeroThrottleEngaged;
	float dampingZeroThrottleDisengaged;

	PxU32 gearCount;   // reverse + neutral + forward gears
	PxU32 neutralGear;
	float ratios[32];
	float finalRatio;
	float switchTime;
	float upRatios[32];
	float downRatios[32];
	float autoboxLatency;
	float clutchStrength;

	float torqueRatios[kMaxWheels];
	PxU32 frontWheels[2];
	PxU32 rearWheels[2];
	float frontBias;
	float frontTarget;
	float rearBias;
	float rearTarget;
	float centerBias;
	float centerTarget;
	float differentialRate;

	float dragCoefficient; // 0.5 * air density * CdA
};

struct EvInput
{
	float throttle;
	float clutch;       // 0 engaged, 1 disengaged
	PxU32 targetGear;   // gearbox index, or 0xff for the autobox
	PxU32 substeps;
	PxU32 wake;         // non-zero when the driver wants to move (throttle, steering, gear change)
};

struct EvWheelInput
{
	float steer;              // radians, positive to the left
	float brakeTorque;        // N m
	float wheelDamping;       // N m per rad/s (rolling resistance as viscous drag)
	float suspensionDamping;  // N s/m
};

struct EvWheelOutput
{
	PxRigidActor* actor;
	PxMaterial* material;
	PxU32 grounded;
	float jounce;
	float jounceSpeed;
	float contactPoint[3];
	float contactNormal[3];
	float load;
	float rotationSpeed;
	float rotationAngle;
	float longitudinalSlip;
	float lateralSlip;
	float longitudinalForce;
	float lateralForce;
	float longitudinalSpeed;
	float lateralSpeed;
	float friction;
};

struct EvOutput
{
	float engineOmega;
	PxU32 currentGear;
	PxU32 targetGear;
	float clutchSlip;
	PxU32 sleeping;
};

namespace
{
// Road queries skip the vehicle's own chassis and trigger shapes.
class ChassisFilter : public PxQueryFilterCallback
{
public:
	const PxRigidActor* chassis = NULL;

	PxQueryHitType::Enum preFilter(const PxFilterData&, const PxShape* shape, const PxRigidActor* actor, PxHitFlags&) override
	{
		if (actor == chassis) return PxQueryHitType::eNONE;
		if (shape && (shape->getFlags() & PxShapeFlag::eTRIGGER_SHAPE)) return PxQueryHitType::eNONE;
		return PxQueryHitType::eBLOCK;
	}

	PxQueryHitType::Enum postFilter(const PxFilterData&, const PxQueryHit&, const PxShape*, const PxRigidActor*) override
	{
		return PxQueryHitType::eBLOCK;
	}
};
} // namespace

struct EngineVehicle
{
	PxRigidDynamic* actor;
	PxU32 nbWheels;

	PxVehicleFrame frame;
	PxVehicleAxleDescription axleDesc;
	PxVehicleRigidBodyParams rigidBodyParams;
	PxTransform cmassPose;
	PxReal sprungMassTotal;
	EvWheelParams wheelInput[kMaxWheels];

	PxVehicleWheelParams wheelParams[kMaxWheels];
	PxVehicleSuspensionParams suspensionParams[kMaxWheels];
	PxVehicleSuspensionStateCalculationParams suspensionStateCalc;
	PxVehicleSuspensionComplianceParams complianceParams[kMaxWheels];
	PxVehicleSuspensionForceParams suspensionForceParams[kMaxWheels];
	PxVehicleAntiRollForceParams antiRollParams[kMaxAntiRoll];
	PxU32 antiRollCount;
	PxVehicleTireForceParams tireParams[kMaxWheels];
	PxReal latStiffYPerLoad[kMaxWheels];
	PxReal longStiffPerLoad[kMaxWheels];
	PxReal longStiff[kMaxWheels]; // longStiffPerLoad x rest load, before the per-substep stability cap
	PxVehiclePhysXSuspensionLimitConstraintParams limitParams[kMaxWheels];

	PxVehicleEngineParams engineParams;
	PxVehicleGearboxParams gearboxParams;
	PxVehicleAutoboxParams autoboxParams;
	PxVehicleClutchCommandResponseParams clutchResponseParams;
	PxVehicleClutchParams clutchParams;
	PxVehicleFourWheelDriveDifferentialParams diffParams;
	PxReal dragCoefficient;

	PxVehiclePhysXRoadGeometryQueryParams queryParams;
	PxVehiclePhysXMaterialFriction frictions[64];
	PxVehiclePhysXMaterialFrictionParams frictionParams;
	ChassisFilter filter;

	PxVehicleRigidBodyState rigidBodyState;
	PxVehicleRoadGeometryState roadGeom[kMaxWheels];
	PxVehiclePhysXRoadGeometryQueryState queryState[kMaxWheels];
	PxVehicleSuspensionState suspensionStates[kMaxWheels];
	PxVehicleSuspensionComplianceState complianceStates[kMaxWheels];
	PxVehicleSuspensionForce suspensionForces[kMaxWheels];
	PxVehicleAntiRollTorque antiRollTorque;
	PxVehicleTireGripState gripStates[kMaxWheels];
	PxVehicleTireDirectionState directionStates[kMaxWheels];
	PxVehicleTireSpeedState speedStates[kMaxWheels];
	PxVehicleTireSlipState slipStates[kMaxWheels];
	PxVehicleTireCamberAngleState camberStates[kMaxWheels];
	PxVehicleTireStickyState stickyStates[kMaxWheels];
	PxVehicleTireForce tireForces[kMaxWheels];
	PxVehicleWheelRigidBody1dState wheelStates[kMaxWheels];
	PxVehicleWheelActuationState actuationStates[kMaxWheels];
	PxReal brakeResponses[kMaxWheels];
	PxReal steerResponses[kMaxWheels];

	PxVehicleEngineState engineState;
	PxVehicleGearboxState gearboxState;
	PxVehicleAutoboxState autoboxState;
	PxVehicleClutchCommandResponseState clutchResponseState;
	PxVehicleEngineDriveThrottleCommandResponseState throttleResponseState;
	PxVehicleDifferentialState diffState;
	PxVehicleWheelConstraintGroupState constraintGroupState;
	PxVehicleClutchSlipState clutchSlipState;

	PxVehiclePhysXConstraints constraints;
	bool hasParams;
};

namespace
{
template <typename T>
PxVehicleArrayData<T> arrayOf(T* data)
{
	PxVehicleArrayData<T> a;
	a.setData(data);
	return a;
}

void resetStates(EngineVehicle& v, PxU32 gear)
{
	v.rigidBodyState.setToDefault();
	v.antiRollTorque.setToDefault();
	for (PxU32 i = 0; i < kMaxWheels; i++)
	{
		v.roadGeom[i].setToDefault();
		v.queryState[i].setToDefault();
		v.suspensionStates[i].setToDefault();
		v.complianceStates[i].setToDefault();
		v.suspensionForces[i].setToDefault();
		v.gripStates[i].setToDefault();
		v.directionStates[i].setToDefault();
		v.speedStates[i].setToDefault();
		v.slipStates[i].setToDefault();
		v.camberStates[i].setToDefault();
		v.stickyStates[i].setToDefault();
		v.tireForces[i].setToDefault();
		v.wheelStates[i].setToDefault();
		v.actuationStates[i].setToDefault();
		v.brakeResponses[i] = 0.0f;
		v.steerResponses[i] = 0.0f;
	}
	v.engineState.setToDefault();
	v.engineState.rotationSpeed = v.hasParams ? v.engineParams.idleOmega : 0.0f;
	v.gearboxState.setToDefault();
	v.gearboxState.currentGear = gear;
	v.gearboxState.targetGear = gear;
	v.autoboxState.setToDefault();
	v.clutchResponseState.setToDefault();
	v.throttleResponseState.setToDefault();
	v.diffState.setToDefault();
	v.constraintGroupState.setToDefault();
	v.clutchSlipState.setToDefault();
	for (PxU32 i = 0; i < kMaxWheels; i++) v.constraints.constraintStates[i].setToDefault();
	PxVehicleConstraintsDirtyStateUpdate(v.constraints);
}

// Suspension geometry, sprung masses and the load-scaled tyre stiffnesses depend on the chassis' mass and centre of mass,
// which C# may change at any step; recomputed whenever either differs from the last values used.
void updateMassDependent(EngineVehicle& v)
{
	const PxReal mass = v.actor->getMass();
	const PxTransform cmass = v.actor->getCMassLocalPose();
	v.rigidBodyParams.mass = mass;
	v.rigidBodyParams.moi = v.actor->getMassSpaceInertiaTensor();
	if (mass == v.sprungMassTotal && cmass.p == v.cmassPose.p && cmass.q == v.cmassPose.q) return;
	v.sprungMassTotal = mass;
	v.cmassPose = cmass;

	const PxTransform toCmass = cmass.getInverse();
	PxVec3 coordinates[kMaxWheels];
	for (PxU32 i = 0; i < v.nbWheels; i++)
	{
		const EvWheelParams& w = v.wheelInput[i];
		// Vehicle2 attaches the suspension where the wheel centre sits at full compression and lets it drop by travelDist.
		const PxVec3 topActor(w.mount[0], w.mount[1] - (w.restLength - w.travel), w.mount[2]);
		PxVehicleSuspensionParams& s = v.suspensionParams[i];
		s.suspensionAttachment = toCmass * PxTransform(topActor);
		s.suspensionTravelDir = toCmass.q.rotate(PxVec3(0, -1, 0));
		s.suspensionTravelDist = w.travel;
		s.wheelAttachment = PxTransform(PxIdentity);
		coordinates[i] = s.suspensionAttachment.p;
	}

	PxReal sprung[kMaxWheels];
	if (!PxVehicleComputeSprungMasses(v.nbWheels, coordinates, mass, PxVehicleAxes::ePosY, sprung))
		for (PxU32 i = 0; i < v.nbWheels; i++) sprung[i] = mass / PxReal(v.nbWheels);

	const PxReal g = 9.81f;
	for (PxU32 i = 0; i < v.nbWheels; i++)
	{
		const PxReal m = PxMax(sprung[i], 1e-3f * mass);
		v.suspensionForceParams[i].sprungMass = m;
		PxVehicleTireForceParams& t = v.tireParams[i];
		t.restLoad = m * g;
		t.latStiffY = v.latStiffYPerLoad[i] * t.restLoad;
		v.longStiff[i] = v.longStiffPerLoad[i] * t.restLoad;
		t.longStiff = v.longStiff[i];
	}
}

void writeOutputs(EngineVehicle& v, EvWheelOutput* wheels, EvOutput* out, bool sleeping)
{
	for (PxU32 i = 0; i < v.nbWheels; i++)
	{
		EvWheelOutput& o = wheels[i];
		const bool grounded = v.roadGeom[i].hitState && PxVehicleIsWheelOnGround(v.suspensionStates[i]);
		o.actor = grounded ? v.queryState[i].actor : NULL;
		o.material = grounded ? v.queryState[i].material : NULL;
		o.grounded = grounded ? 1u : 0u;
		const PxReal jounce = v.suspensionStates[i].jounce;
		o.jounce = (jounce == PX_VEHICLE_UNSPECIFIED_JOUNCE) ? 0.0f : jounce;
		o.jounceSpeed = v.suspensionStates[i].jounceSpeed;
		const PxVec3 p = v.queryState[i].hitPosition;
		const PxVec3 n = v.roadGeom[i].plane.n;
		o.contactPoint[0] = p.x; o.contactPoint[1] = p.y; o.contactPoint[2] = p.z;
		o.contactNormal[0] = n.x; o.contactNormal[1] = n.y; o.contactNormal[2] = n.z;
		o.load = grounded ? v.suspensionForces[i].normalForce : 0.0f;
		o.rotationSpeed = v.wheelStates[i].rotationSpeed;
		o.rotationAngle = v.wheelStates[i].rotationAngle;
		o.longitudinalSlip = v.slipStates[i].slips[PxVehicleTireDirectionModes::eLONGITUDINAL];
		o.lateralSlip = v.slipStates[i].slips[PxVehicleTireDirectionModes::eLATERAL];
		const PxVec3 lngDir = v.directionStates[i].directions[PxVehicleTireDirectionModes::eLONGITUDINAL];
		const PxVec3 latDir = v.directionStates[i].directions[PxVehicleTireDirectionModes::eLATERAL];
		o.longitudinalForce = v.tireForces[i].forces[PxVehicleTireDirectionModes::eLONGITUDINAL].dot(lngDir);
		o.lateralForce = v.tireForces[i].forces[PxVehicleTireDirectionModes::eLATERAL].dot(latDir);
		o.longitudinalSpeed = v.speedStates[i].speedStates[PxVehicleTireDirectionModes::eLONGITUDINAL];
		o.lateralSpeed = v.speedStates[i].speedStates[PxVehicleTireDirectionModes::eLATERAL];
		o.friction = v.gripStates[i].friction;
	}
	out->engineOmega = v.engineState.rotationSpeed;
	out->currentGear = v.gearboxState.currentGear;
	out->targetGear = v.gearboxState.targetGear;
	out->clutchSlip = v.clutchSlipState.clutchSlip;
	out->sleeping = sleeping ? 1u : 0u;
}

bool isSleeping(const PxRigidDynamic& actor) { return actor.getScene() && actor.isSleeping(); }
} // namespace

// Returns the ABI version and writes the byte sizes of EvParams, EvWheelParams, EvInput, EvWheelInput, EvWheelOutput,
// EvOutput into sizes[0..count).
EV_EXPORT PxU32 engine_vehicle_abi(PxU32* sizes, PxU32 count)
{
	const PxU32 all[] = { sizeof(EvParams), sizeof(EvWheelParams), sizeof(EvInput), sizeof(EvWheelInput),
		sizeof(EvWheelOutput), sizeof(EvOutput) };
	for (PxU32 i = 0; i < count && i < sizeof(all) / sizeof(all[0]); i++) sizes[i] = all[i];
	return kAbiVersion;
}

// Wraps an existing dynamic actor. The vehicle integrates gravity itself, so the actor's gravity is turned off until
// engine_vehicle_destroy. Returns NULL when the actor is not a PxRigidDynamic in a scene or the wheel count is out of range.
EV_EXPORT EngineVehicle* engine_vehicle_create(PxRigidActor* chassis, PxU32 wheelCount, PxU32 initialGear)
{
	PxRigidDynamic* actor = chassis ? chassis->is<PxRigidDynamic>() : NULL;
	if (!actor || !actor->getScene() || wheelCount < 1 || wheelCount > kMaxWheels) return NULL;

	void* memory = PxGetFoundation().getAllocatorCallback().allocate(sizeof(EngineVehicle), "EngineVehicle", __FILE__, __LINE__);
	if (!memory) return NULL;
	PxMemZero(memory, sizeof(EngineVehicle));
	EngineVehicle* v = new (memory) EngineVehicle();
	v->actor = actor;
	v->nbWheels = wheelCount;
	v->frame.lngAxis = PxVehicleAxes::eNegZ;
	v->frame.latAxis = PxVehicleAxes::eNegX;
	v->frame.vrtAxis = PxVehicleAxes::ePosY;
	v->axleDesc.setToDefault();
	// One "axle" holding every wheel in index order: axle grouping only matters to the component classes not used here.
	PxU32 ids[kMaxWheels];
	for (PxU32 i = 0; i < wheelCount; i++) ids[i] = i;
	v->axleDesc.addAxle(wheelCount, ids);
	v->sprungMassTotal = -1.0f;
	v->cmassPose = PxTransform(PxIdentity);

	v->suspensionStateCalc.suspensionJounceCalculationType = PxVehicleSuspensionJounceCalculationType::eRAYCAST;
	v->suspensionStateCalc.limitSuspensionExpansionVelocity = false;
	for (PxU32 i = 0; i < kMaxWheels; i++)
	{
		v->complianceParams[i].wheelToeAngle.clear();
		v->complianceParams[i].wheelCamberAngle.clear();
		v->complianceParams[i].suspForceAppPoint.clear();
		v->complianceParams[i].suspForceAppPoint.addPair(0.0f, PxVec3(PxZero));
		v->complianceParams[i].tireForceAppPoint.clear();
		v->complianceParams[i].tireForceAppPoint.addPair(0.0f, PxVec3(PxZero));
		v->limitParams[i].restitution = 0.0f;
		v->limitParams[i].directionForSuspensionLimitConstraint = PxVehiclePhysXSuspensionLimitConstraintParams::eROAD_GEOMETRY_NORMAL;
	}
	v->clutchParams.accuracyMode = PxVehicleClutchAccuracyMode::eBEST_POSSIBLE;
	v->clutchParams.estimateIterations = 5;
	v->diffParams.setToDefault();

	v->filter.chassis = actor;
	v->queryParams.roadGeometryQueryType = PxVehiclePhysXRoadGeometryQueryType::eRAYCAST;
	v->queryParams.filterData = PxQueryFilterData(PxQueryFlag::eSTATIC | PxQueryFlag::eDYNAMIC | PxQueryFlag::ePREFILTER);
	v->queryParams.filterCallback = &v->filter;
	v->frictionParams.materialFrictions = v->frictions;
	v->frictionParams.nbMaterialFrictions = 0;
	v->frictionParams.defaultFriction = 1.0f;

	PxVehicleConstraintsCreate(v->axleDesc, actor->getScene()->getPhysics(), *actor, v->constraints);
	resetStates(*v, initialGear);
	actor->setActorFlag(PxActorFlag::eDISABLE_GRAVITY, true);
	return v;
}

// releaseNative = 0 when the chassis actor (and maybe PxPhysics) is already gone: only the vehicle's memory is freed.
EV_EXPORT void engine_vehicle_destroy(EngineVehicle* v, PxU32 releaseNative)
{
	if (!v) return;
	if (releaseNative)
	{
		PxVehicleConstraintsDestroy(v->constraints);
		v->actor->setActorFlag(PxActorFlag::eDISABLE_GRAVITY, false);
	}
	v->~EngineVehicle();
	PxGetFoundation().getAllocatorCallback().deallocate(v);
}

EV_EXPORT void engine_vehicle_set_params(EngineVehicle* v, const EvParams* p, const EvWheelParams* wheels)
{
	if (!v || !p || !wheels || p->wheelCount != v->nbWheels) return;
	for (PxU32 i = 0; i < v->nbWheels; i++)
	{
		const EvWheelParams& w = wheels[i];
		v->wheelInput[i] = w;
		PxVehicleWheelParams& wp = v->wheelParams[i];
		wp.radius = w.radius;
		wp.halfWidth = w.halfWidth;
		wp.mass = w.mass;
		wp.moi = w.moi;
		v->suspensionForceParams[i].stiffness = w.stiffness;
		PxVehicleTireForceParams& t = v->tireParams[i];
		t.latStiffX = w.latStiffX;
		t.camberStiff = 0.0f;
		for (PxU32 k = 0; k < 3; k++)
		{
			t.frictionVsSlip[k][0] = w.frictionVsSlip[2 * k];
			t.frictionVsSlip[k][1] = w.frictionVsSlip[2 * k + 1];
		}
		t.loadFilter[0][0] = 0.0f; t.loadFilter[0][1] = 0.0f;
		t.loadFilter[1][0] = 3.0f; t.loadFilter[1][1] = 3.0f;
		v->latStiffYPerLoad[i] = w.latStiffYPerLoad;
		v->longStiffPerLoad[i] = w.longStiffPerLoad;
	}
	v->sprungMassTotal = -1.0f; // forces the geometry and load-scaled values to be rebuilt
	updateMassDependent(*v);

	v->antiRollCount = PxMin(p->antiRollCount, kMaxAntiRoll);
	for (PxU32 i = 0; i < v->antiRollCount; i++)
	{
		v->antiRollParams[i].wheel0 = p->antiRollWheel0[i];
		v->antiRollParams[i].wheel1 = p->antiRollWheel1[i];
		v->antiRollParams[i].stiffness = p->antiRollStiffness[i];
	}

	PxVehicleEngineParams& e = v->engineParams;
	e.torqueCurve.clear();
	for (PxU32 i = 0; i < PxMin(p->torqueCurveCount, 8u); i++) e.torqueCurve.addPair(p->torqueCurveX[i], p->torqueCurveY[i]);
	e.peakTorque = p->peakTorque;
	e.moi = p->engineMoi;
	e.idleOmega = p->idleOmega;
	e.maxOmega = p->maxOmega;
	e.dampingRateFullThrottle = p->dampingFullThrottle;
	e.dampingRateZeroThrottleClutchEngaged = p->dampingZeroThrottleEngaged;
	e.dampingRateZeroThrottleClutchDisengaged = p->dampingZeroThrottleDisengaged;
	if (!v->hasParams) v->engineState.rotationSpeed = e.idleOmega;

	PxVehicleGearboxParams& g = v->gearboxParams;
	g.nbRatios = PxMin(p->gearCount, 32u);
	g.neutralGear = p->neutralGear;
	for (PxU32 i = 0; i < 32; i++)
	{
		g.ratios[i] = p->ratios[i];
		v->autoboxParams.upRatios[i] = p->upRatios[i];
		v->autoboxParams.downRatios[i] = p->downRatios[i];
	}
	g.finalRatio = p->finalRatio;
	g.switchTime = p->switchTime;
	v->autoboxParams.latency = p->autoboxLatency;
	if (v->gearboxState.currentGear >= g.nbRatios) v->gearboxState.currentGear = g.nbRatios - 1;
	if (v->gearboxState.targetGear >= g.nbRatios) v->gearboxState.targetGear = g.nbRatios - 1;
	v->clutchResponseParams.maxResponse = p->clutchStrength;

	PxVehicleFourWheelDriveDifferentialParams& d = v->diffParams;
	d.setToDefault();
	for (PxU32 i = 0; i < v->nbWheels; i++)
	{
		d.torqueRatios[i] = p->torqueRatios[i];
		d.aveWheelSpeedRatios[i] = p->torqueRatios[i];
	}
	d.frontWheelIds[0] = p->frontWheels[0]; d.frontWheelIds[1] = p->frontWheels[1];
	d.rearWheelIds[0] = p->rearWheels[0]; d.rearWheelIds[1] = p->rearWheels[1];
	d.frontBias = p->frontBias; d.frontTarget = p->frontTarget;
	d.rearBias = p->rearBias; d.rearTarget = p->rearTarget;
	d.centerBias = p->centerBias; d.centerTarget = p->centerTarget;
	d.rate = p->differentialRate;

	v->dragCoefficient = p->dragCoefficient;
	v->hasParams = true;
}

// Tyre friction multiplier per PhysX material (TyreSurface.Grip), and the multiplier for any other material.
EV_EXPORT void engine_vehicle_set_frictions(EngineVehicle* v, PxMaterial* const* materials, const float* frictions, PxU32 count,
	float defaultFriction)
{
	if (!v) return;
	const PxU32 n = PxMin(count, PxU32(sizeof(v->frictions) / sizeof(v->frictions[0])));
	for (PxU32 i = 0; i < n; i++)
	{
		v->frictions[i].material = materials[i];
		v->frictions[i].friction = frictions[i];
	}
	v->frictionParams.nbMaterialFrictions = n;
	v->frictionParams.defaultFriction = defaultFriction;
}

// Stops wheels and engine and clears every simulation state (after a teleport), leaving the gearbox in gearIndex.
EV_EXPORT void engine_vehicle_reset(EngineVehicle* v, PxU32 gearIndex)
{
	if (!v) return;
	resetStates(*v, v->hasParams ? PxMin(gearIndex, v->gearboxParams.nbRatios - 1) : gearIndex);
}

EV_EXPORT void engine_vehicle_step(EngineVehicle* v, PxScene* scene, float dt, const EvInput* in, const EvWheelInput* wheelInputs,
	EvWheelOutput* wheelOutputs, EvOutput* out)
{
	if (!v || !scene || !in || !wheelInputs || !wheelOutputs || !out || !v->hasParams || !(dt > 0.0f)) return;
	EngineVehicle& V = *v;
	PxRigidDynamic& actor = *V.actor;
	const PxU32 n = V.nbWheels;

	PxVehicleSimulationContext context;
	context.setToDefault();
	context.frame = V.frame;
	context.gravity = scene->getGravity();
	// The default sticky-tyre damping (1 and 0.1 per second) only eases a car to rest: on a 12% slope it lets a parked
	// car slide on at the activation speed. Damping this stiff holds it, creeping about g sin(slope) / damping.
	context.tireStickyParams.stickyParams[PxVehicleTireDirectionModes::eLONGITUDINAL].damping = kStickyDamping;
	context.tireStickyParams.stickyParams[PxVehicleTireDirectionModes::eLATERAL].damping = kStickyDamping;

	// Actor begin: wake on driver intent; a sleeping chassis keeps its wheels and engine at rest.
	if (in->wake && isSleeping(actor)) actor.wakeUp();
	if (isSleeping(actor))
	{
		for (PxU32 i = 0; i < n; i++)
		{
			V.wheelStates[i].rotationSpeed = 0.0f;
			V.wheelStates[i].correctedRotationSpeed = 0.0f;
			PxVehiclePhysXConstraintState& c = V.constraints.constraintStates[i];
			c.tireActiveStatus[0] = c.tireActiveStatus[1] = false;
			c.suspActiveStatus = false;
		}
		PxVehicleConstraintsDirtyStateUpdate(V.constraints);
		V.engineState.rotationSpeed = V.engineParams.idleOmega;
		writeOutputs(V, wheelOutputs, out, true);
		return;
	}
	updateMassDependent(V);
	PxVehicleReadRigidBodyStateFromPhysXActor(actor, V.rigidBodyState);

	// Aerodynamic drag, applied by the rigid body update through its external force.
	{
		const PxVec3 vel = V.rigidBodyState.linearVelocity;
		V.rigidBodyState.externalForce = vel * (-V.dragCoefficient * vel.magnitude());
		V.rigidBodyState.externalTorque = PxVec3(PxZero);
	}

	// Commands: steering and brakes arrive per wheel already resolved (Ackermann, bias, handbrake) by C#.
	for (PxU32 i = 0; i < n; i++)
	{
		const EvWheelInput& w = wheelInputs[i];
		V.steerResponses[i] = w.steer;
		V.brakeResponses[i] = w.brakeTorque;
		V.wheelParams[i].dampingRate = w.wheelDamping;
		V.suspensionForceParams[i].damping = w.suspensionDamping;
	}
	PxReal throttle = in->throttle;
	PxU32 targetGear = in->targetGear;
	if (targetGear == PxVehicleEngineDriveTransmissionCommandState::eAUTOMATIC_GEAR)
		PxVehicleAutoBoxUpdate(V.engineParams, V.gearboxParams, V.autoboxParams, V.engineState, V.gearboxState, dt,
			targetGear, V.autoboxState, throttle);
	else
		V.autoboxState.setToDefault();
	PxVehicleGearCommandResponseUpdate(targetGear, V.gearboxParams, V.gearboxState);
	PxVehicleClutchCommandResponseLinearUpdate(in->clutch, V.clutchResponseParams, V.clutchResponseState);
	V.throttleResponseState.commandResponse = throttle;

	const PxVehicleArrayData<const PxVehicleWheelParams> wheelParams = arrayOf<const PxVehicleWheelParams>(V.wheelParams);
	const PxVehicleArrayData<const PxVehicleSuspensionParams> suspensionParams = arrayOf<const PxVehicleSuspensionParams>(V.suspensionParams);
	const PxVehicleArrayData<const PxReal> brakes = arrayOf<const PxReal>(V.brakeResponses);
	PxVehicleArrayData<PxVehicleWheelRigidBody1dState> wheelStates = arrayOf(V.wheelStates);
	const PxVehicleArrayData<const PxVehicleWheelRigidBody1dState> wheelStatesConst = arrayOf<const PxVehicleWheelRigidBody1dState>(V.wheelStates);
	PxVehicleArrayData<PxVehicleWheelActuationState> actuation = arrayOf(V.actuationStates);
	const PxVehicleArrayData<const PxVehicleWheelActuationState> actuationConst = arrayOf<const PxVehicleWheelActuationState>(V.actuationStates);
	const PxVehicleArrayData<const PxVehicleTireForce> tireForces = arrayOf<const PxVehicleTireForce>(V.tireForces);
	const PxVehicleArrayData<const PxVehicleSuspensionForce> suspensionForces = arrayOf<const PxVehicleSuspensionForce>(V.suspensionForces);

	PxVehicleDifferentialStateUpdate(V.axleDesc, V.diffParams, wheelStatesConst, dt, V.diffState, V.constraintGroupState);
	PxVehicleEngineDriveActuationStateUpdate(V.axleDesc, V.gearboxParams, brakes, V.throttleResponseState, V.gearboxState,
		V.diffState, V.clutchResponseState, actuation);

	for (PxU32 i = 0; i < n; i++)
		PxVehiclePhysXRoadGeometryQueryUpdate(V.wheelParams[i], V.suspensionParams[i], V.queryParams, V.frictionParams,
			V.steerResponses[i], V.rigidBodyState, *scene, NULL, V.frame, V.roadGeom[i], &V.queryState[i]);

	const PxU32 substeps = PxClamp(in->substeps, 1u, 16u);
	const PxReal sdt = dt / PxReal(substeps);
	PxVehicleSizedArrayData<const PxVehicleAntiRollForceParams> antiRoll;
	antiRoll.setDataAndCount(V.antiRollParams, V.antiRollCount);
	for (PxU32 step = 0; step < substeps; step++)
	{
		for (PxU32 i = 0; i < n; i++)
		{
			PxVehicleSuspensionStateUpdate(V.wheelParams[i], V.suspensionParams[i], V.suspensionStateCalc,
				V.suspensionForceParams[i].stiffness, V.suspensionForceParams[i].damping,
				V.steerResponses[i], V.roadGeom[i], V.rigidBodyState, sdt, context.frame, context.gravity, V.suspensionStates[i]);
			PxVehicleSuspensionComplianceUpdate(V.suspensionParams[i], V.complianceParams[i], V.suspensionStates[i], V.complianceStates[i]);
			PxVehicleSuspensionForceUpdate(V.suspensionParams[i], V.suspensionForceParams[i], V.roadGeom[i], V.suspensionStates[i],
				V.complianceStates[i], V.rigidBodyState, context.gravity, V.rigidBodyParams.mass, V.suspensionForces[i]);
		}
		if (V.antiRollCount > 0)
			PxVehicleAntiRollForceUpdate(suspensionParams, antiRoll, arrayOf<const PxVehicleSuspensionState>(V.suspensionStates),
				arrayOf<const PxVehicleSuspensionComplianceState>(V.complianceStates), V.rigidBodyState, V.antiRollTorque);
		else
			V.antiRollTorque.setToDefault();

		for (PxU32 i = 0; i < n; i++)
		{
			PxVehicleTireDirsUpdate(V.suspensionParams[i], V.steerResponses[i], V.roadGeom[i], V.complianceStates[i],
				V.rigidBodyState, context.frame, V.directionStates[i]);
			PxVehicleTireSlipSpeedsUpdate(V.wheelParams[i], V.suspensionParams[i], V.steerResponses[i], V.suspensionStates[i],
				V.directionStates[i], V.rigidBodyState, V.roadGeom[i], context.frame, V.speedStates[i]);
			PxVehicleTireSlipsUpdate(V.wheelParams[i], context.tireSlipParams, V.actuationStates[i], V.speedStates[i],
				V.wheelStates[i], V.slipStates[i]);
			// The wheel spin is integrated explicitly against the tyre force, so a stiff tyre over a slow wheel overshoots
			// every substep and the wheel chatters (the creep and lost traction this causes never settle). Cap the
			// longitudinal stiffness where one substep would at most cancel the slip speed: moi x denominator / (r^2 dt),
			// the denominator being the one PxVehicleTireSlipsUpdate just divided by. Full stiffness returns with speed.
			{
				const PxVehicleWheelActuationState& act = V.actuationStates[i];
				const PxReal r = V.wheelParams[i].radius;
				const PxReal denominator = PxAbs(V.speedStates[i].speedStates[PxVehicleTireDirectionModes::eLONGITUDINAL])
					+ ((act.isBrakeApplied || act.isDriveApplied) ? context.tireSlipParams.minActiveLongSlipDenominator
						: context.tireSlipParams.minPassiveLongSlipDenominator);
				const PxReal stable = V.wheelParams[i].moi * denominator / (r * r * sdt);
				// A wheel the brake holds locked is not integrated (the drivetrain pins it at zero), so it needs no cap,
				// and capping it would let a braked car slide down a slope.
				const bool locked = act.isBrakeApplied && V.wheelStates[i].rotationSpeed == 0.0f;
				V.tireParams[i].longStiff = locked ? V.longStiff[i] : PxMin(V.longStiff[i], stable);
			}
			PxVehicleTireCamberAnglesUpdate(V.suspensionParams[i], V.steerResponses[i], V.roadGeom[i], V.complianceStates[i],
				V.rigidBodyState, context.frame, V.camberStates[i]);
			PxVehicleTireGripUpdate(V.tireParams[i], V.roadGeom[i], V.suspensionStates[i], V.suspensionForces[i],
				V.slipStates[i], V.gripStates[i]);
			PxVehicleTireStickyStateUpdate(V.axleDesc, V.wheelParams[i], context.tireStickyParams, actuationConst,
				V.gripStates[i], V.speedStates[i], V.wheelStates[i], sdt, V.stickyStates[i]);
			PxVehicleTireSlipsAccountingForStickyStatesUpdate(V.stickyStates[i], V.slipStates[i]);
			PxVehicleTireForcesUpdate(V.wheelParams[i], V.suspensionParams[i], V.tireParams[i], V.complianceStates[i],
				V.gripStates[i], V.directionStates[i], V.slipStates[i], V.camberStates[i], V.rigidBodyState, V.tireForces[i]);
		}

		PxVehicleGearboxUpdate(V.gearboxParams, sdt, V.gearboxState);
		PxVehicleEngineDrivetrainUpdate(V.axleDesc, wheelParams, V.engineParams, V.clutchParams, V.gearboxParams, brakes,
			actuationConst, tireForces, V.gearboxState, V.throttleResponseState, V.clutchResponseState, V.diffState,
			&V.constraintGroupState, sdt, wheelStates, V.engineState, V.clutchSlipState);

		PxVehicleRigidBodyUpdate(V.axleDesc, V.rigidBodyParams, suspensionForces, tireForces, &V.antiRollTorque, sdt,
			context.gravity, V.rigidBodyState);
	}

	for (PxU32 i = 0; i < n; i++)
		PxVehicleWheelRotationAngleUpdate(V.wheelParams[i], V.actuationStates[i], V.suspensionStates[i], V.speedStates[i],
			context.thresholdForwardSpeedForWheelAngleIntegration, dt, V.wheelStates[i]);

	PxVehicleConstraintsDirtyStateUpdate(V.constraints);
	const PxReal stickyLng = context.tireStickyParams.stickyParams[PxVehicleTireDirectionModes::eLONGITUDINAL].damping;
	const PxReal stickyLat = context.tireStickyParams.stickyParams[PxVehicleTireDirectionModes::eLATERAL].damping;
	for (PxU32 i = 0; i < n; i++)
		PxVehiclePhysXConstraintStatesUpdate(V.suspensionParams[i], V.limitParams[i], V.suspensionStates[i], V.complianceStates[i],
			V.roadGeom[i].plane.n, stickyLng, stickyLat, V.directionStates[i], V.stickyStates[i], V.rigidBodyState,
			V.constraints.constraintStates[i]);

	// Actor end: velocities go to the chassis, which PhysX then integrates with contacts and the constraints above.
	PxVehicleWriteRigidBodyStateToPhysXActor(PxVehiclePhysXActorUpdateMode::eAPPLY_VELOCITY, V.rigidBodyState, dt, actor);
	const PxReal wakeReset = 20.0f * 0.02f;
	PxVehiclePhysxActorKeepAwakeCheck(V.axleDesc, wheelParams, wheelStatesConst, 0.5f * wakeReset, wakeReset, &V.gearboxState, actor);

	writeOutputs(V, wheelOutputs, out, false);
}
