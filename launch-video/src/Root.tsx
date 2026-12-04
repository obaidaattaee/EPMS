import { Composition } from "remotion";
import { MyComposition } from "./Composition";
import { EpmsLaunchPro } from "./pro/EpmsLaunchPro";

export const RemotionRoot: React.FC = () => {
  return (
    <>
      <MyComposition />
      <Composition
        id="EpmsLaunchPro"
        component={EpmsLaunchPro}
        durationInFrames={1314}
        fps={30}
        width={1920}
        height={1080}
      />
    </>
  );
};
