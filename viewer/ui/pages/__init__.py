# -*- coding: utf-8 -*-
"""各业务页面的 mixin。App 通过多继承组合它们。"""

from .common import CommonPages
from .officer import OfficerPages
from .growth import GrowthPages
from .skill import SkillPages
from .team import TeamPages
from .marks import MarksPages
from .castles import CastlePages
from .deploy import DeployPages

__all__ = ["CommonPages", "OfficerPages", "GrowthPages", "SkillPages",
           "TeamPages", "MarksPages", "CastlePages", "DeployPages"]
