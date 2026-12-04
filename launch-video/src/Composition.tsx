import { Composition } from "remotion";
import { TransitionSeries, linearTiming } from "@remotion/transitions";
import { fade } from "@remotion/transitions/fade";
import { slide } from "@remotion/transitions/slide";
import {
  AiScene,
  BilingualScene,
  CtaScene,
  DashboardScene,
  DeployScene,
  HookScene,
  LifecycleScene,
  RevealScene,
} from "./scenes";

// Scene lengths: 120+120+150+120+150+135+105+135 = 1035 frames.
// Seven 15-frame transitions overlap: 1035 - 105 = 930 frames (31 s at 30 fps).
export const EpmsLaunch: React.FC = () => {
  return (
    <TransitionSeries name="EPMS launch">
      <TransitionSeries.Sequence name="Hook" durationInFrames={120}>
        <HookScene />
      </TransitionSeries.Sequence>
      <TransitionSeries.Transition
        presentation={fade()}
        timing={linearTiming({ durationInFrames: 15 })}
      />
      <TransitionSeries.Sequence name="Brand reveal" durationInFrames={120}>
        <RevealScene />
      </TransitionSeries.Sequence>
      <TransitionSeries.Transition
        presentation={slide({ direction: "from-right" })}
        timing={linearTiming({ durationInFrames: 15 })}
      />
      <TransitionSeries.Sequence name="Lifecycle" durationInFrames={150}>
        <LifecycleScene />
      </TransitionSeries.Sequence>
      <TransitionSeries.Transition
        presentation={fade()}
        timing={linearTiming({ durationInFrames: 15 })}
      />
      <TransitionSeries.Sequence name="Bilingual" durationInFrames={120}>
        <BilingualScene />
      </TransitionSeries.Sequence>
      <TransitionSeries.Transition
        presentation={slide({ direction: "from-right" })}
        timing={linearTiming({ durationInFrames: 15 })}
      />
      <TransitionSeries.Sequence name="Dashboard" durationInFrames={150}>
        <DashboardScene />
      </TransitionSeries.Sequence>
      <TransitionSeries.Transition
        presentation={fade()}
        timing={linearTiming({ durationInFrames: 15 })}
      />
      <TransitionSeries.Sequence name="AI assistant" durationInFrames={135}>
        <AiScene />
      </TransitionSeries.Sequence>
      <TransitionSeries.Transition
        presentation={slide({ direction: "from-right" })}
        timing={linearTiming({ durationInFrames: 15 })}
      />
      <TransitionSeries.Sequence name="Deployment" durationInFrames={105}>
        <DeployScene />
      </TransitionSeries.Sequence>
      <TransitionSeries.Transition
        presentation={fade()}
        timing={linearTiming({ durationInFrames: 15 })}
      />
      <TransitionSeries.Sequence name="Call to action" durationInFrames={135}>
        <CtaScene />
      </TransitionSeries.Sequence>
    </TransitionSeries>
  );
};

export const MyComposition = () => {
  return (
    <Composition
      id="EpmsLaunch"
      component={EpmsLaunch}
      durationInFrames={930}
      fps={30}
      width={1920}
      height={1080}
    />
  );
};
