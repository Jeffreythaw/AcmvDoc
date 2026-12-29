"""Pure-Python Singapore ACMV/MEP IFC element classifier and preset loader.

Reads ALL colors, ACI IDs, lineweights, halftone flags, CP 83 layer names, and
matching tokens directly from ``config/acmv-doc-config.json`` without duplicating
any color or layer table in code.

This module uses only the Python standard library so it can be unit-tested
without Blender, Bonsai, FreeCAD, or IfcOpenShell installed.
"""

from __future__ import annotations

from dataclasses import dataclass, field
import json
import os
from pathlib import Path
import re
from typing import Any, Iterable, Mapping, Sequence


CONFIG_FILENAME = "acmv-doc-config.json"
CTB_GUIDE_FILENAME = "CTB_Mapping_Guide.csv"
CONFIG_ENV_VAR = "ACMV_CONFIG_PATH"

# IFC entity class buckets (structural/semantic categories only; no colors/layers here)
NON_PHYSICAL_IFC_CLASSES = frozenset(
    {
        "IfcProject",
        "IfcSite",
        "IfcBuilding",
        "IfcBuildingStorey",
        "IfcSpace",
        "IfcOpeningElement",
        "IfcGrid",
        "IfcGridAxis",
        "IfcAnnotation",
        "IfcVirtualElement",
        "IfcSystem",
        "IfcDistributionSystem",
        "IfcBuildingSystem",
        "IfcZone",
        "IfcGroup",
    }
)

ARCHITECTURAL_IFC_CLASSES = frozenset(
    {
        "IfcWall",
        "IfcWallStandardCase",
        "IfcWallElementedCase",
        "IfcCurtainWall",
        "IfcDoor",
        "IfcDoorStandardCase",
        "IfcWindow",
        "IfcWindowStandardCase",
        "IfcCovering",
        "IfcRoof",
        "IfcStair",
        "IfcStairFlight",
        "IfcRamp",
        "IfcRampFlight",
        "IfcRailing",
        "IfcFurnishingElement",
        "IfcFurniture",
        "IfcShadingDevice",
        "IfcChimney",
        "IfcPlate",
        "IfcPlateStandardCase",
        "IfcSlab",
        "IfcSlabStandardCase",
        "IfcSlabElementedCase",
    }
)

STRUCTURAL_IFC_CLASSES = frozenset(
    {
        "IfcBeam",
        "IfcBeamStandardCase",
        "IfcColumn",
        "IfcColumnStandardCase",
        "IfcFooting",
        "IfcPile",
        "IfcMember",
        "IfcMemberStandardCase",
        "IfcReinforcingBar",
        "IfcReinforcingMesh",
        "IfcTendon",
        "IfcTendonAnchor",
        "IfcStructuralItem",
        "IfcStructuralMember",
        "IfcStructuralCurveMember",
        "IfcStructuralSurfaceMember",
        "IfcStructuralConnection",
        "IfcDiscreteAccessory",
        "IfcMechanicalFastener",
    }
)

ELECTRICAL_IFC_CLASSES = frozenset(
    {
        "IfcCableCarrierSegment",
        "IfcCableCarrierFitting",
        "IfcCableSegment",
        "IfcCableFitting",
        "IfcElectricDistributionBoard",
        "IfcDistributionBoard",
        "IfcElectricAppliance",
        "IfcElectricFlowStorageDevice",
        "IfcElectricGenerator",
        "IfcElectricMotor",
        "IfcElectricTimeControl",
        "IfcJunctionBox",
        "IfcLightFixture",
        "IfcLamp",
        "IfcOutlet",
        "IfcSwitchingDevice",
        "IfcTransformer",
        "IfcProtectiveDevice",
        "IfcProtectiveDeviceTrippingUnit",
        "IfcCommunicationsAppliance",
        "IfcAudioVisualAppliance",
        "IfcSolarDevice",
    }
)

PLUMBING_IFC_CLASSES = frozenset(
    {
        "IfcSanitaryTerminal",
        "IfcWasteTerminal",
        "IfcInterceptor",
        "IfcStackTerminal",
    }
)

FIRE_PROTECTION_IFC_CLASSES = frozenset(
    {
        "IfcFireSuppressionTerminal",
        "IfcAlarm",
    }
)

DUCT_IFC_CLASSES = frozenset(
    {
        "IfcDuctSegment",
        "IfcDuctFitting",
        "IfcDuctSilencer",
        "IfcDamper",
    }
)

AIR_TERMINAL_IFC_CLASSES = frozenset(
    {
        "IfcAirTerminal",
        "IfcAirTerminalBox",
    }
)

PIPE_IFC_CLASSES = frozenset(
    {
        "IfcPipeSegment",
        "IfcPipeFitting",
        "IfcValve",
        "IfcFlowMeter",
    }
)

ACMV_EQUIPMENT_IFC_CLASSES = frozenset(
    {
        "IfcChiller",
        "IfcCoolingTower",
        "IfcCooledBeam",
        "IfcCoil",
        "IfcCompressor",
        "IfcCondenser",
        "IfcEvaporativeCooler",
        "IfcEvaporator",
        "IfcFan",
        "IfcHeatExchanger",
        "IfcHumidifier",
        "IfcPump",
        "IfcTank",
        "IfcUnitaryEquipment",
        "IfcBoiler",
        "IfcAirToAirHeatRecovery",
        "IfcFilter",
        "IfcSpaceHeater",
        "IfcTubeBundle",
        "IfcFlowMovingDevice",
        "IfcEnergyConversionDevice",
        "IfcFlowTreatmentDevice",
    }
)

# Priority order for duct/terminal system matching (life-safety & specific first)
DUCT_SYSTEM_PRIORITY = (
    "SmokeControl",
    "FreshAir",
    "ExhaustAir",
    "ReturnAir",
    "SupplyAir",
    "MechVentStructure",
)

# Priority order for pipe system matching
PIPE_SYSTEM_PRIORITY = (
    "ChilledWaterSupply",
    "ChilledWaterReturn",
    "CondensateDrain",
)

# Unambiguous IFC4 PredefinedType values for air systems
IFC_AIR_PREDEFINED_MAP = {
    "SMOKE": "SmokeControl",
    "SMOKECONTROL": "SmokeControl",
    "SMOKEEXTRACT": "SmokeControl",
    "PRESSURIZATION": "SmokeControl",
    "FRESHAIR": "FreshAir",
    "OUTDOORAIR": "FreshAir",
    "MAKEUPAIR": "FreshAir",
    "EXHAUST": "ExhaustAir",
    "EXHAUSTAIR": "ExhaustAir",
    "RETURNAIR": "ReturnAir",
    "SUPPLYAIR": "SupplyAir",
    "VENTILATION": "MechVentStructure",
}

# Unambiguous IFC4 PredefinedType values for pipe systems
IFC_PIPE_PREDEFINED_MAP = {
    "CONDENSATE": "CondensateDrain",
}

# Non-ACMV IFC4 IfcDistributionSystem.PredefinedType values
IFC_FIRE_SYSTEM_PREDEFINED = frozenset({"FIREPROTECTION", "SPRINKLER"})
IFC_PLUMBING_SYSTEM_PREDEFINED = frozenset(
    {
        "DOMESTICCOLDWATER",
        "DOMESTICHOTWATER",
        "DRAINAGE",
        "SEWAGE",
        "STORMWATER",
        "WASTEWATER",
        "RAINWATER",
        "SANITARY",
        "WATER",
        "MUNICIPALSOLIDWASTE",
    }
)
IFC_ELECTRICAL_SYSTEM_PREDEFINED = frozenset(
    {
        "ELECTRICAL",
        "LIGHTING",
        "DATA",
        "COMMUNICATION",
        "SECURITY",
        "POWERGENERATION",
        "SIGNAL",
        "EARTHING",
        "LIGHTNINGPROTECTION",
        "AUDIOVISUAL",
        "CONTROL",
    }
)

# Non-ACMV pipe wording guard so sanitary/fire drainage is not misread as CondensateDrain
NON_ACMV_FIRE_TOKENS = (
    "Fire",
    "Sprinkler",
    "Hydrant",
    "Hose Reel",
    "Wet Riser",
    "Dry Riser",
    "FP",
)
NON_ACMV_PLUMBING_TOKENS = (
    "Sanitary",
    "Sewage",
    "Stormwater",
    "Storm Water",
    "Rainwater",
    "Foul Water",
    "Soil Pipe",
    "Waste Water",
    "Wastewater",
    "Domestic Cold Water",
    "Domestic Hot Water",
    "DCW",
    "DHW",
    "Potable Water",
    "PUB Water",
)
NON_ACMV_ELECTRICAL_TOKENS = (
    "Electrical",
    "Power",
    "Lighting",
    "Cable Tray",
    "Conduit",
    "ELV",
    "Data",
)

# Pset keys that commonly carry Revit/IFC MEP system classification metadata
RELEVANT_PSET_KEY_FRAGMENTS = (
    "system",
    "service",
    "classification",
    "discipline",
    "medium",
    "fluid",
)

_NON_LAYER_CHAR_RE = re.compile(r"[^A-Z0-9\-_]")
_MULTI_HYPHEN_RE = re.compile(r"-{2,}")
_CAMEL_SPLIT_RE = re.compile(r"([a-z])([A-Z])")


@dataclass(frozen=True)
class RgbColor:
    """8-bit RGB color loaded from acmv-doc-config.json."""

    r: int
    g: int
    b: int

    def as_float_rgb(self) -> tuple[float, float, float]:
        return (self.r / 255.0, self.g / 255.0, self.b / 255.0)

    def as_float_rgba(self, alpha: float = 1.0) -> tuple[float, float, float, float]:
        return (self.r / 255.0, self.g / 255.0, self.b / 255.0, alpha)

    def as_linear_rgba(self, alpha: float = 1.0) -> tuple[float, float, float, float]:
        """Convert sRGB 0..255 to scene-linear RGBA for Blender Principled BSDF."""
        return (
            _srgb_channel_to_linear(self.r / 255.0),
            _srgb_channel_to_linear(self.g / 255.0),
            _srgb_channel_to_linear(self.b / 255.0),
            alpha,
        )

    def as_hex(self) -> str:
        return f"#{self.r:02X}{self.g:02X}{self.b:02X}"


@dataclass(frozen=True)
class StyleRule:
    """Single styling rule hydrated from config/acmv-doc-config.json."""

    key: str
    display_name: str
    category_group: str  # "acmv" | "link" | "non_acmv_mep"
    rgb: RgbColor
    aci_color: int
    lineweight_mm: float
    projection_lineweight: int
    cut_lineweight: int
    halftone: bool
    cp83_layer: str
    filter_name: str = ""
    match_mode: str = ""
    match_tokens: tuple[str, ...] = ()
    built_in_categories: tuple[str, ...] = ()
    notes: str = ""


@dataclass(frozen=True)
class AcmvPresetConfig:
    """Parsed preset from config/acmv-doc-config.json."""

    source_path: Path
    schema_version: str
    standard_reference: str
    template_name: str
    export_setup_name: str
    output_root_subfolder: str
    links: Mapping[str, StyleRule]
    non_acmv_mep: Mapping[str, StyleRule]
    acmv_systems: Mapping[str, StyleRule]
    acmv_system_order: tuple[str, ...]

    def all_rules(self) -> list[StyleRule]:
        rules: list[StyleRule] = []
        rules.extend(self.links.values())
        rules.extend(self.non_acmv_mep.values())
        for key in self.acmv_system_order:
            rules.append(self.acmv_systems[key])
        return rules


@dataclass(frozen=True)
class IfcElementInfo:
    """App-agnostic representation of an IFC element for classification."""

    ifc_class: str
    predefined_type: str = ""
    object_type: str = ""
    name: str = ""
    description: str = ""
    system_names: tuple[str, ...] = ()
    system_predefined_types: tuple[str, ...] = ()
    system_object_types: tuple[str, ...] = ()
    pset_values: tuple[str, ...] = ()
    source_file: str = ""
    global_id: str = ""


@dataclass(frozen=True)
class ClassificationResult:
    """Outcome of classifying a single element."""

    status: str  # "styled" | "unclassified" | "skipped_non_physical"
    style: StyleRule | None
    reason: str
    matched_token: str = ""


@dataclass
class ClassificationSummary:
    """Aggregated counts for reporting without guessing unknown elements."""

    total_inspected: int = 0
    styled_total: int = 0
    skipped_non_physical: int = 0
    unclassified_count: int = 0
    counts_by_key: dict[str, int] = field(default_factory=dict)
    rules_by_key: dict[str, StyleRule] = field(default_factory=dict)
    unclassified_items: list[dict[str, str]] = field(default_factory=list)

    def record(
        self,
        element_label: str,
        info: IfcElementInfo,
        result: ClassificationResult,
    ) -> None:
        self.total_inspected += 1
        if result.status == "styled" and result.style is not None:
            self.styled_total += 1
            key = result.style.key
            self.counts_by_key[key] = self.counts_by_key.get(key, 0) + 1
            self.rules_by_key[key] = result.style
        elif result.status == "skipped_non_physical":
            self.skipped_non_physical += 1
        else:
            self.unclassified_count += 1
            self.unclassified_items.append(
                {
                    "label": element_label,
                    "ifc_class": info.ifc_class,
                    "predefined_type": info.predefined_type,
                    "systems": ", ".join(info.system_names),
                    "reason": result.reason,
                }
            )

    def format_text_report(self, config_path: Path | None = None) -> str:
        lines: list[str] = ["ACMV Classification Summary"]
        if config_path is not None:
            lines.append(f"Config: {config_path}")
        lines.append(
            f"Inspected: {self.total_inspected} | Styled: {self.styled_total} | "
            f"Unclassified (left untouched): {self.unclassified_count} | "
            f"Skipped non-physical: {self.skipped_non_physical}"
        )
        if self.counts_by_key:
            lines.append("Styled Breakdown:")
            for key, count in sorted(self.counts_by_key.items()):
                rule = self.rules_by_key[key]
                lines.append(
                    f"  - {rule.display_name} [{rule.cp83_layer}]: {count} "
                    f"(RGB {rule.rgb.r},{rule.rgb.g},{rule.rgb.b}; ACI {rule.aci_color}; "
                    f"{rule.lineweight_mm:.2f} mm; halftone={'Yes' if rule.halftone else 'No'})"
                )
        if self.unclassified_items:
            lines.append(
                f"Unclassified Elements ({self.unclassified_count} — not colored):"
            )
            for item in self.unclassified_items[:20]:
                lines.append(
                    f"  - {item['label']} ({item['ifc_class']}): {item['reason']}"
                )
            if len(self.unclassified_items) > 20:
                lines.append(f"  ... and {len(self.unclassified_items) - 20} more")
        return "\n".join(lines)


def _srgb_channel_to_linear(value: float) -> float:
    if value <= 0.04045:
        return value / 12.92
    return ((value + 0.055) / 1.055) ** 2.4


def build_cp83_layer_name(layer_base: str, system_modifier: str | None = None) -> str:
    """Mirror AcmvDoc.Core.Standards.Cp83LayerMapper.BuildLayerName."""
    if not layer_base or not layer_base.strip():
        raise ValueError("CP 83 layer base cannot be empty.")

    def _normalize(raw: str) -> str:
        upper = raw.strip().upper().replace(" ", "-")
        cleaned = _NON_LAYER_CHAR_RE.sub("", upper)
        return _MULTI_HYPHEN_RE.sub("-", cleaned)

    normalized_base = _normalize(layer_base)
    if not system_modifier or not system_modifier.strip():
        return normalized_base.rstrip("-")

    normalized_mod = _normalize(system_modifier).strip("-")
    if not normalized_mod:
        return normalized_base.rstrip("-")

    if normalized_base.endswith("-"):
        combined = f"{normalized_base}{normalized_mod}"
    else:
        combined = f"{normalized_base}-{normalized_mod}"
    return _MULTI_HYPHEN_RE.sub("-", combined).strip("-")


def resolve_config_path(
    explicit_path: str | os.PathLike[str] | None = None,
    search_roots: Sequence[str | os.PathLike[str]] | None = None,
) -> Path:
    """Locate ``config/acmv-doc-config.json`` without duplicating preset data in code."""
    if explicit_path:
        candidate = Path(explicit_path).expanduser().resolve()
        if not candidate.is_file():
            raise FileNotFoundError(
                f"ACMV config file not found at explicit path: {candidate}"
            )
        return candidate

    env_path = os.environ.get(CONFIG_ENV_VAR, "").strip()
    if env_path:
        candidate = Path(env_path).expanduser().resolve()
        if candidate.is_file():
            return candidate
        raise FileNotFoundError(
            f"ACMV config file set via {CONFIG_ENV_VAR} not found: {candidate}"
        )

    roots: list[Path] = []
    if search_roots:
        for root in search_roots:
            roots.append(Path(root).expanduser().resolve())
    roots.append(Path(__file__).resolve().parent)
    roots.append(Path.cwd().resolve())

    checked: list[Path] = []
    seen: set[Path] = set()
    for root in roots:
        current = root if root.is_dir() else root.parent
        for parent in (current, *current.parents):
            for rel in (Path("config") / CONFIG_FILENAME, Path(CONFIG_FILENAME)):
                candidate = parent / rel
                if candidate in seen:
                    continue
                seen.add(candidate)
                checked.append(candidate)
                if candidate.is_file():
                    return candidate

    checked_preview = ", ".join(str(p) for p in checked[:6])
    raise FileNotFoundError(
        f"Could not locate {CONFIG_FILENAME}. Set {CONFIG_ENV_VAR} or select "
        f"config/{CONFIG_FILENAME} explicitly. Checked: {checked_preview}"
    )


def load_preset_config(
    config_path: str | os.PathLike[str] | None = None,
    search_roots: Sequence[str | os.PathLike[str]] | None = None,
) -> AcmvPresetConfig:
    """Load and validate all styling rules from ``config/acmv-doc-config.json``."""
    resolved = resolve_config_path(config_path, search_roots=search_roots)
    with resolved.open("r", encoding="utf-8") as fh:
        raw = json.load(fh)

    if not isinstance(raw, dict):
        raise ValueError(f"Invalid ACMV config JSON root in {resolved}")

    def _parse_rgb(node: Mapping[str, Any], label: str) -> RgbColor:
        rgb = node.get("Rgb")
        if not isinstance(rgb, Mapping):
            raise ValueError(f"Missing Rgb object for {label} in {resolved}")
        return RgbColor(int(rgb["R"]), int(rgb["G"]), int(rgb["B"]))

    links: dict[str, StyleRule] = {}
    raw_links = raw.get("Links") or {}
    if not isinstance(raw_links, Mapping) or not raw_links:
        raise ValueError(f"Missing Links section in {resolved}")
    for key, item in raw_links.items():
        links[key] = StyleRule(
            key=key,
            display_name=str(item.get("DisplayName", key)),
            category_group="link",
            rgb=_parse_rgb(item, f"Links.{key}"),
            aci_color=int(item["AciColor"]),
            lineweight_mm=float(item["LineweightMm"]),
            projection_lineweight=int(item.get("ProjectionLineWeight", 1)),
            cut_lineweight=int(item.get("CutLineWeight", 1)),
            halftone=bool(item.get("Halftone", True)),
            cp83_layer=build_cp83_layer_name(str(item["Cp83LayerBase"])),
            match_mode="Keywords",
            match_tokens=tuple(str(k) for k in item.get("Keywords", []) if str(k).strip()),
            notes=str(item.get("Notes", "")),
        )

    non_acmv_mep: dict[str, StyleRule] = {}
    for item in raw.get("NonAcmvMepServices") or []:
        key = str(item["Key"])
        non_acmv_mep[key] = StyleRule(
            key=key,
            display_name=str(item.get("DisplayName", key)),
            category_group="non_acmv_mep",
            rgb=_parse_rgb(item, f"NonAcmvMepServices.{key}"),
            aci_color=int(item["AciColor"]),
            lineweight_mm=float(item["LineweightMm"]),
            projection_lineweight=int(item.get("ProjectionLineWeight", 1)),
            cut_lineweight=int(item.get("CutLineWeight", 1)),
            halftone=bool(item.get("Halftone", True)),
            cp83_layer=build_cp83_layer_name(str(item["Cp83LayerBase"])),
            built_in_categories=tuple(
                str(c) for c in item.get("BuiltInCategories", []) if str(c).strip()
            ),
            notes=str(item.get("Notes", "")),
        )

    acmv_systems: dict[str, StyleRule] = {}
    acmv_order: list[str] = []
    raw_systems = raw.get("AcmvSystems") or []
    if not isinstance(raw_systems, list) or not raw_systems:
        raise ValueError(f"Missing AcmvSystems section in {resolved}")
    for item in raw_systems:
        key = str(item["Key"])
        acmv_order.append(key)
        acmv_systems[key] = StyleRule(
            key=key,
            display_name=str(item.get("DisplayName", key)),
            category_group="acmv",
            rgb=_parse_rgb(item, f"AcmvSystems.{key}"),
            aci_color=int(item["AciColor"]),
            lineweight_mm=float(item["LineweightMm"]),
            projection_lineweight=int(item.get("ProjectionLineWeight", 4)),
            cut_lineweight=int(item.get("CutLineWeight", 5)),
            halftone=bool(item.get("Halftone", False)),
            cp83_layer=build_cp83_layer_name(
                str(item["Cp83LayerBase"]),
                item.get("Cp83SystemModifier"),
            ),
            filter_name=str(item.get("FilterName", "")),
            match_mode=str(item.get("MatchMode", "")),
            match_tokens=tuple(
                str(t) for t in item.get("MatchTokens", []) if str(t).strip()
            ),
            built_in_categories=tuple(
                str(c) for c in item.get("BuiltInCategories", []) if str(c).strip()
            ),
            notes=str(item.get("Notes", "")),
        )

    view_template = raw.get("ViewTemplate") or {}
    dwg_export = raw.get("DwgExport") or {}
    output_cfg = raw.get("Output") or {}

    return AcmvPresetConfig(
        source_path=resolved,
        schema_version=str(raw.get("SchemaVersion", "")),
        standard_reference=str(raw.get("StandardReference", "")),
        template_name=str(view_template.get("TemplateName", "")),
        export_setup_name=str(dwg_export.get("ExportSetupName", "")),
        output_root_subfolder=str(output_cfg.get("OutputRootSubfolder", "")),
        links=links,
        non_acmv_mep=non_acmv_mep,
        acmv_systems=acmv_systems,
        acmv_system_order=tuple(acmv_order),
    )


def match_whole_token(text: str, token: str) -> bool:
    """Return True if ``token`` matches a complete word/code inside ``text``.

    Prevents short codes like ``RA``, ``EA``, ``CD``, ``SA``, ``FA``, ``OA``,
    ``MV`` from matching inside unrelated words such as ``Radiator``, ``Area``,
    ``Head``, ``Beam``, ``SCDF``, ``Sanitary``, or ``ACMV``.

    Token boundaries treat whitespace, hyphens, underscores, slashes, dots,
    colons, parentheses, and string ends as separators, while letters/digits
    adjacent to the token prevent a match. Multi-word tokens (e.g. ``Supply Air``)
    also match underscore/hyphen/CamelCase variants (``Supply_Air``, ``SupplyAir``).
    """
    if not text or not token:
        return False

    cleaned_token = token.strip()
    if not cleaned_token:
        return False

    candidates = (text, _CAMEL_SPLIT_RE.sub(r"\1 \2", text))

    words = [w for w in re.split(r"[\s_\-]+", cleaned_token) if w]
    if not words:
        return False

    if len(words) == 1:
        core = re.escape(words[0])
    else:
        core = r"[\s_\-]+".join(re.escape(w) for w in words)

    pattern = re.compile(rf"(?<![A-Za-z0-9]){core}(?![A-Za-z0-9])", re.IGNORECASE)
    return any(pattern.search(candidate) is not None for candidate in candidates)


def find_matching_token(texts: Iterable[str], tokens: Iterable[str]) -> str | None:
    """Return the first matching token across ``texts``, or None."""
    non_empty_texts = [t for t in texts if t and t.strip()]
    if not non_empty_texts:
        return None
    for token in tokens:
        for text in non_empty_texts:
            if match_whole_token(text, token):
                return token
    return None


def extract_relevant_pset_values(psets: Mapping[str, Mapping[str, Any]] | None) -> tuple[str, ...]:
    """Extract system/service-related string values from IFC property sets."""
    if not psets:
        return ()
    values: list[str] = []
    for pset_name, props in psets.items():
        if not isinstance(props, Mapping):
            continue
        pset_lower = str(pset_name).lower()
        pset_relevant = any(frag in pset_lower for frag in RELEVANT_PSET_KEY_FRAGMENTS)
        for key, value in props.items():
            if value is None or isinstance(value, (bool, dict, list, tuple)):
                continue
            key_lower = str(key).lower()
            if pset_relevant or any(frag in key_lower for frag in RELEVANT_PSET_KEY_FRAGMENTS):
                text = str(value).strip()
                if text and text.upper() not in ("NOTDEFINED", "USERDEFINED", "NONE", "N/A"):
                    values.append(text)
    return tuple(values)


def _normalize_predefined(value: str) -> str:
    return re.sub(r"[^A-Z0-9]", "", value.strip().upper())


def _collect_signal_texts(info: IfcElementInfo) -> tuple[list[str], list[str]]:
    """Split signal strings into high-confidence system texts and element texts."""
    system_texts = [
        t
        for t in (
            *info.system_names,
            *info.system_object_types,
            *info.pset_values,
        )
        if t and t.strip()
    ]
    element_texts = [
        t
        for t in (
            info.object_type,
            info.name,
            info.description,
        )
        if t and t.strip()
    ]
    return system_texts, element_texts


def _match_non_acmv_system(
    info: IfcElementInfo,
    config: AcmvPresetConfig,
) -> ClassificationResult | None:
    """Check whether an IFC element is explicitly assigned to a non-ACMV MEP system."""
    sys_predefined = {_normalize_predefined(p) for p in info.system_predefined_types if p}
    if sys_predefined & IFC_FIRE_SYSTEM_PREDEFINED:
        rule = config.non_acmv_mep.get("FireProtection") or config.links.get("MepCoordination")
        if rule:
            return ClassificationResult(
                "styled", rule, "IFC distribution system PredefinedType is Fire Protection"
            )
    if sys_predefined & IFC_ELECTRICAL_SYSTEM_PREDEFINED:
        rule = config.non_acmv_mep.get("Electrical") or config.links.get("MepCoordination")
        if rule:
            return ClassificationResult(
                "styled", rule, "IFC distribution system PredefinedType is Electrical"
            )

    system_texts, element_texts = _collect_signal_texts(info)
    all_texts = [*system_texts, *element_texts]

    # Check condensate explicitly before plumbing drainage so condensate drain stays ACMV
    condensate_rule = config.acmv_systems.get("CondensateDrain")
    has_explicit_condensate = False
    if condensate_rule:
        strict_cond_tokens = [t for t in condensate_rule.match_tokens if t.lower() != "drain"]
        has_explicit_condensate = find_matching_token(all_texts, strict_cond_tokens) is not None

    if not has_explicit_condensate:
        if sys_predefined & IFC_PLUMBING_SYSTEM_PREDEFINED:
            rule = config.non_acmv_mep.get("Plumbing") or config.links.get("MepCoordination")
            if rule:
                return ClassificationResult(
                    "styled", rule, "IFC distribution system PredefinedType is Plumbing/Sanitary"
                )
        matched_fire = find_matching_token(all_texts, NON_ACMV_FIRE_TOKENS)
        if matched_fire:
            rule = config.non_acmv_mep.get("FireProtection") or config.links.get("MepCoordination")
            if rule:
                return ClassificationResult(
                    "styled",
                    rule,
                    f"Matched non-ACMV Fire Protection token '{matched_fire}'",
                    matched_token=matched_fire,
                )
        matched_plbg = find_matching_token(all_texts, NON_ACMV_PLUMBING_TOKENS)
        if matched_plbg:
            rule = config.non_acmv_mep.get("Plumbing") or config.links.get("MepCoordination")
            if rule:
                return ClassificationResult(
                    "styled",
                    rule,
                    f"Matched non-ACMV Plumbing token '{matched_plbg}'",
                    matched_token=matched_plbg,
                )
        matched_elec = find_matching_token(all_texts, NON_ACMV_ELECTRICAL_TOKENS)
        if matched_elec:
            rule = config.non_acmv_mep.get("Electrical") or config.links.get("MepCoordination")
            if rule:
                return ClassificationResult(
                    "styled",
                    rule,
                    f"Matched non-ACMV Electrical token '{matched_elec}'",
                    matched_token=matched_elec,
                )

    return None


def _match_acmv_air_system(
    info: IfcElementInfo,
    config: AcmvPresetConfig,
    is_terminal: bool,
) -> ClassificationResult:
    """Classify ducts, duct fittings, dampers, silencers, and air terminals."""
    system_texts, element_texts = _collect_signal_texts(info)
    search_stages = [
        ("system/pset metadata", system_texts),
        ("element name/type", element_texts),
    ]

    def _resolve_air_rule(base_key: str, reason: str, matched: str = "") -> ClassificationResult:
        if is_terminal:
            if base_key == "SupplyAir" and "SupplyDiffusers" in config.acmv_systems:
                return ClassificationResult(
                    "styled", config.acmv_systems["SupplyDiffusers"], reason, matched
                )
            if base_key in ("ReturnAir", "ExhaustAir") and "ReturnDiffusers" in config.acmv_systems:
                return ClassificationResult(
                    "styled", config.acmv_systems["ReturnDiffusers"], reason, matched
                )
        rule = config.acmv_systems.get(base_key)
        if rule is None:
            return ClassificationResult(
                "unclassified", None, f"System key '{base_key}' missing from config"
            )
        return ClassificationResult("styled", rule, reason, matched)

    # 1. Check explicit IFC system/element PredefinedType enum values (unambiguous only)
    for raw_predef in (*info.system_predefined_types, info.predefined_type):
        norm = _normalize_predefined(raw_predef)
        if norm in IFC_AIR_PREDEFINED_MAP:
            mapped_key = IFC_AIR_PREDEFINED_MAP[norm]
            smoke_rule = config.acmv_systems.get("SmokeControl")
            if smoke_rule:
                smoke_tok = find_matching_token([*system_texts, *element_texts], smoke_rule.match_tokens)
                if smoke_tok:
                    return _resolve_air_rule(
                        "SmokeControl",
                        f"Matched SmokeControl token '{smoke_tok}' (takes priority over {norm})",
                        smoke_tok,
                    )
            if mapped_key == "MechVentStructure":
                for specific_key in ("FreshAir", "ExhaustAir", "ReturnAir", "SupplyAir"):
                    rule = config.acmv_systems.get(specific_key)
                    if rule:
                        tok = find_matching_token([*system_texts, *element_texts], rule.match_tokens)
                        if tok:
                            return _resolve_air_rule(
                                specific_key,
                                f"Matched {specific_key} token '{tok}'",
                                tok,
                            )
            return _resolve_air_rule(
                mapped_key, f"Matched IFC PredefinedType '{raw_predef}'", raw_predef
            )

    # 2. Check configured MatchTokens from acmv-doc-config.json (system metadata first, then element)
    for stage_label, texts in search_stages:
        if not texts:
            continue
        for sys_key in DUCT_SYSTEM_PRIORITY:
            rule = config.acmv_systems.get(sys_key)
            if rule is None:
                continue
            tokens = list(rule.match_tokens)
            if is_terminal and sys_key == "SupplyAir":
                diff_rule = config.acmv_systems.get("SupplyDiffusers")
                if diff_rule:
                    tokens.extend(diff_rule.match_tokens)
                tokens.append("SAD")
            elif is_terminal and sys_key == "ReturnAir":
                diff_rule = config.acmv_systems.get("ReturnDiffusers")
                if diff_rule:
                    tokens.extend(diff_rule.match_tokens)
                tokens.append("RAG")
            elif is_terminal and sys_key == "ExhaustAir":
                tokens.append("EAG")

            matched = find_matching_token(texts, tokens)
            if matched is not None:
                return _resolve_air_rule(
                    sys_key,
                    f"Matched '{matched}' in {stage_label}",
                    matched,
                )

    return ClassificationResult(
        "unclassified",
        None,
        f"No identifiable ACMV air system on {info.ifc_class} (not guessing)",
    )


def _match_acmv_pipe_system(
    info: IfcElementInfo,
    config: AcmvPresetConfig,
) -> ClassificationResult:
    """Classify pipes, pipe fittings, and valves."""
    non_acmv = _match_non_acmv_system(info, config)
    if non_acmv is not None:
        return non_acmv

    system_texts, element_texts = _collect_signal_texts(info)
    search_stages = [
        ("system/pset metadata", system_texts),
        ("element name/type", element_texts),
    ]

    # 1. Check unambiguous IFC PredefinedType values (e.g. CONDENSATE)
    for raw_predef in (*info.system_predefined_types, info.predefined_type):
        norm = _normalize_predefined(raw_predef)
        if norm in IFC_PIPE_PREDEFINED_MAP:
            mapped_key = IFC_PIPE_PREDEFINED_MAP[norm]
            rule = config.acmv_systems.get(mapped_key)
            if rule:
                return ClassificationResult(
                    "styled", rule, f"Matched IFC PredefinedType '{raw_predef}'", raw_predef
                )

    # 2. Match configured MatchTokens from acmv-doc-config.json
    for stage_label, texts in search_stages:
        if not texts:
            continue
        for sys_key in PIPE_SYSTEM_PRIORITY:
            rule = config.acmv_systems.get(sys_key)
            if rule is None:
                continue
            matched = find_matching_token(texts, rule.match_tokens)
            if matched is not None:
                return ClassificationResult(
                    "styled",
                    rule,
                    f"Matched '{matched}' in {stage_label}",
                    matched,
                )

    # 3. Explicitly report ambiguous CHILLEDWATER system without Supply/Return distinction
    sys_predef = {_normalize_predefined(p) for p in info.system_predefined_types if p}
    if "CHILLEDWATER" in sys_predef:
        return ClassificationResult(
            "unclassified",
            None,
            "IFC system is CHILLEDWATER but neither Supply (CHWS) nor Return (CHWR) is specified (not guessing)",
        )

    return ClassificationResult(
        "unclassified",
        None,
        f"No identifiable ACMV or MEP piping system on {info.ifc_class} (not guessing)",
    )


def _classify_source_link(
    source_file: str,
    config: AcmvPresetConfig,
) -> StyleRule | None:
    """Fallback discipline classification by linked/source file keywords from JSON."""
    if not source_file or not source_file.strip():
        return None
    upper = source_file.upper()
    for key in ("Structural", "Architectural", "MepCoordination"):
        rule = config.links.get(key)
        if rule is None:
            continue
        for kw in rule.match_tokens:
            if kw.upper() in upper:
                return rule
    return None


def classify_element(
    info: IfcElementInfo,
    config: AcmvPresetConfig,
) -> ClassificationResult:
    """Classify an IFC element into a StyleRule from ``acmv-doc-config.json``.

    Never guesses an ACMV system when metadata is missing or ambiguous; returns
    ``status="unclassified"`` with ``style=None`` instead.
    """
    ifc_class = (info.ifc_class or "").strip()
    if not ifc_class:
        return ClassificationResult("unclassified", None, "Missing IFC class")

    if ifc_class in NON_PHYSICAL_IFC_CLASSES:
        return ClassificationResult(
            "skipped_non_physical", None, f"Non-physical/spatial IFC entity ({ifc_class})"
        )

    # 1. Structural elements -> muted grey Structural Link style
    if ifc_class in STRUCTURAL_IFC_CLASSES:
        rule = config.links.get("Structural")
        if rule:
            return ClassificationResult(
                "styled", rule, f"Structural IFC class ({ifc_class})"
            )

    # 2. Architectural elements -> muted grey Architectural Link style
    if ifc_class in ARCHITECTURAL_IFC_CLASSES:
        if ifc_class.startswith("IfcSlab"):
            predef = _normalize_predefined(info.predefined_type)
            src_rule = _classify_source_link(info.source_file, config)
            if predef == "BASESLAB" or (src_rule and src_rule.key == "Structural"):
                struct_rule = config.links.get("Structural")
                if struct_rule:
                    return ClassificationResult(
                        "styled", struct_rule, f"Structural slab ({ifc_class}/{predef or 'source'})"
                    )
        rule = config.links.get("Architectural")
        if rule:
            return ClassificationResult(
                "styled", rule, f"Architectural IFC class ({ifc_class})"
            )

    # 3. Non-ACMV MEP fixed classes -> muted light grey coordination styles
    if ifc_class in ELECTRICAL_IFC_CLASSES:
        rule = config.non_acmv_mep.get("Electrical") or config.links.get("MepCoordination")
        if rule:
            return ClassificationResult(
                "styled", rule, f"Electrical IFC class ({ifc_class})"
            )

    if ifc_class in PLUMBING_IFC_CLASSES:
        rule = config.non_acmv_mep.get("Plumbing") or config.links.get("MepCoordination")
        if rule:
            return ClassificationResult(
                "styled", rule, f"Plumbing/Sanitary IFC class ({ifc_class})"
            )

    if ifc_class in FIRE_PROTECTION_IFC_CLASSES:
        rule = config.non_acmv_mep.get("FireProtection") or config.links.get("MepCoordination")
        if rule:
            return ClassificationResult(
                "styled", rule, f"Fire Protection IFC class ({ifc_class})"
            )

    # 4. ACMV Ductwork
    if ifc_class in DUCT_IFC_CLASSES:
        return _match_acmv_air_system(info, config, is_terminal=False)

    # 5. ACMV Air Terminals (Diffusers / Grilles)
    if ifc_class in AIR_TERMINAL_IFC_CLASSES:
        return _match_acmv_air_system(info, config, is_terminal=True)

    # 6. Piping (CHWS / CHWR / Condensate vs Fire / Plumbing vs Unclassified)
    if ifc_class in PIPE_IFC_CLASSES:
        return _match_acmv_pipe_system(info, config)

    # 7. ACMV Mechanical Equipment (CategoryOnly in config, unless assigned to Fire/Plumbing/Electrical)
    if ifc_class in ACMV_EQUIPMENT_IFC_CLASSES:
        non_acmv = _match_non_acmv_system(info, config)
        if non_acmv is not None:
            return non_acmv
        rule = config.acmv_systems.get("AcmvEquipment")
        if rule:
            return ClassificationResult(
                "styled", rule, f"ACMV Mechanical Equipment IFC class ({ifc_class})"
            )

    # 8. Generic distribution/proxy elements: only classify if explicitly linked to a known system/discipline
    non_acmv = _match_non_acmv_system(info, config)
    if non_acmv is not None:
        return non_acmv

    src_rule = _classify_source_link(info.source_file, config)
    if src_rule is not None:
        return ClassificationResult(
            "styled", src_rule, f"Matched source link discipline ({src_rule.key})"
        )

    return ClassificationResult(
        "unclassified",
        None,
        f"Unrecognized or unassigned IFC class '{ifc_class}' (not guessing)",
    )
